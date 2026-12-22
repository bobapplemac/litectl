using System.Text.Json;
using System.Text.Json.Nodes;
using Litectl.ConsoleUI;

namespace Litectl.Tests;

public class EndpointPricingTests : ManagerTests
{
    private CatalogModel Model => Catalog.Normalize(ProviderFiles.BuiltIns()["openrouter"].Definition,
        JsonSerializer.SerializeToElement(new { data = Gateway.Models })).Models[0];

    [Fact]
    public void RouterCombinesEndpointAndTierMaximaIndependently()
    {
        var data = JsonSerializer.SerializeToElement(new { data = new { id = FakeGateway.Route, endpoints = new object[]
        {
            new { pricing = new { prompt = "0.0000001", completion = "0.000001", input_cache_read = "0.00000003",
                overrides = new[] { new { min_prompt_tokens = 100, prompt = "0.0000009", completion = "0.000003", input_cache_write_1h = "0.000004" } } } },
            new { pricing = new { prompt = "0.0000003", completion = "0.00000365", input_cache_read = "0.00000001" } }
        } } });
        var estimate = EndpointPrices.Read(Model, data, true);
        Assert.False(estimate.ConditionalPricing);
        Assert.Contains(EndpointPrices.Estimate, estimate.Warnings);
        Assert.Equal(0.0000009m, estimate.Pricing["input_cost_per_token"]);
        Assert.Equal(0.00000365m, estimate.Pricing["output_cost_per_token"]);
        Assert.Equal(0.00000003m, estimate.Pricing["cache_read_input_token_cost"]);
        Assert.Equal(0.000004m, estimate.Pricing["cache_creation_input_token_cost"]);
        Assert.Empty(EndpointPrices.Read(Model with { Id = "other" }, data, true).Pricing);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BackendPriceUnitsAndUnknownRates(bool known)
    {
        var data = JsonSerializer.SerializeToElement(new { id = FakeGateway.Route, providers = new object[]
        {
            new { pricing = new { known = true, input_per_mtok = 0.33m, output_per_mtok = 1.32m } },
            new { pricing = new { known, input_per_mtok = 0.40m, output_per_mtok = 1.40m } }
        } });
        var estimate = EndpointPrices.Read(Model, data, false);
        Assert.Equal(!known, estimate.ConditionalPricing);
        if (!known) { Assert.Empty(estimate.Pricing); return; }
        Assert.Equal(0.0000004m, estimate.Pricing["input_cost_per_token"]);
        Assert.Equal(0.0000014m, estimate.Pricing["output_cost_per_token"]);
        Assert.Equal(2, estimate.Pricing.Count);
    }

    [Fact]
    public async Task InvalidEndpointPricesPreserveExplicitRatesAndStillUpdateMetadata()
    {
        Gateway.Add("a");
        Gateway.Params("a")["input_cost_per_token"] = 0.42m;
        Gateway.Models[0]!["pricing"]!["overrides"] = new JsonArray(new JsonObject { ["prompt"] = "-1" });
        var result = Assert.Single(await Manager.Sync(false, null, default));
        Assert.True(result.Success);
        Assert.Contains(result.Notes!, n => n.Contains("unverified"));
        Assert.DoesNotContain(result.Changes!, c => c.Billing);
        Assert.Equal(0.42m, Gateway.Get("a").Parameters.GetProperty("input_cost_per_token").GetDecimal());
        Assert.Equal(8192, Gateway.Get("a").Info.GetProperty("max_input_tokens").GetInt32());
    }

    [Fact]
    public async Task FirstQualifiedAbsenceDisablesAndNeverDeletes()
    {
        Assert.Equal(1, Config.Threshold);
        Gateway.Add("a");
        await Manager.Sync(false, null, default);
        Gateway.Models.RemoveAt(0);
        Gateway.Calls.Clear();
        var preview = await Manager.Sync(true, null, default);
        Assert.Contains("disable", Assert.Single(preview).Result);
        Assert.Empty(Gateway.Writes);
        await Manager.Sync(false, null, default, preview);
        Assert.True(Gateway.Get("a").Blocked);
        Assert.Equal("PATCH /model/a/update", Assert.Single(Gateway.Writes));
        await Manager.Sync(false, null, default);
        Assert.Single(Gateway.Writes);
    }

    [Fact]
    public async Task ExpiredRouteRequiresFreshEvidenceAndRespectsExclusions()
    {
        Gateway.Add("a");
        Gateway.Add("b", "excluded");
        await Manager.SetSync(Bind("b"), false, default);
        Gateway.Models[0]!["expiration_date"] = "2000-01-01";
        Gateway.Stale = true;
        await Manager.Sync(false, null, default);
        Assert.False(Gateway.Get("a").Blocked);
        Gateway.Stale = false;
        var plan = await Manager.Sync(true, null, default);
        Assert.Contains("disable", Assert.Single(plan).Result);
        Assert.False(Gateway.Get("a").Blocked);
        Assert.True(Assert.Single(await Manager.Sync(false, null, default, plan)).Success);
        Assert.True(Gateway.Get("a").Blocked);
        Assert.False(Gateway.Get("b").Blocked);
    }

    [Fact]
    public void ExpiryIsSpecificToTheFreeRouteAndRequiresFreshEvidence()
    {
        var manifest = ProviderFiles.BuiltIns()["openference"];
        var catalog = Catalog.Normalize(manifest.Definition, JsonSerializer.Deserialize<JsonElement>(FakeGateway.Fixture("openference-models")));
        var model = catalog.Models.Single(m => m.Id == "Qwen4-35B-A3B-Uncensored-Free") with { Expiry = "2001-01-01" };
        var row = Gateway.Add("a");
        var history = new SyncRecord("openference", model.Id, null, Routes.Fingerprint(row), null, DateTimeOffset.UtcNow);
        Availability Check(CatalogModel m, bool fresh) =>
            new CatalogRead(manifest, "scope", catalog with { Models = [m], FreshResponse = fresh }, fresh ? null : "Cached")
                .Check(history, row, Config);
        Assert.True(Check(model, true).ShouldBlock);
        Assert.False(Check(model, false).ShouldBlock);
        Assert.False(Check(model with { FreeRoute = false }, true).ShouldBlock);
        Assert.False(Check(model with { Expiry = "not a date" }, true).ShouldBlock);
        Assert.False(Check(model with { Expiry = "2099-01-01" }, true).ShouldBlock);
    }

    [Fact]
    public void PassiveNoticesStayOutOfTheMainSummary()
    {
        var lines = Tui.SyncLines([new("a", "p", true, "unchanged · Present", [], [EndpointPrices.Estimate, "Provider expiry 2099-01-01"])]);
        Assert.Single(lines);
        Assert.Contains("1 unchanged", lines[0]);
        var delta = new FieldChange("input_cost_per_token", 0m, JsonSerializer.SerializeToElement(0.0000009m));
        Assert.Contains("Free → $0.9/M", Assert.Single(Tui.Differences([delta])));
    }

    private void Openference(string id, string route)
    {
        Gateway.Add(id, "shared", credential: "openference");
        Gateway.Credentials.Add("openference");
        Gateway.Params(id)["model"] = "custom_openai/" + route;
        Gateway.Params(id)["api_base"] = "https://api.openference.com/v1";
        Gateway.Models = new JsonArray(new JsonObject
        {
            ["id"] = route, ["output_modalities"] = new JsonArray("text"),
            ["retires_on"] = "2000-01-01"
        });
    }

    [Fact]
    public async Task RetirementDefaultsToBlockAndRequiresCurrentExactEvidenceForRemoval()
    {
        Openference("a", "Test");
        Openference("sibling", "Test");
        await Manager.SetSync(Bind("sibling"), false, default);
        Assert.False(Config.AutoRemoveRetired);
        Assert.True(Assert.Single(await Manager.Sync(false, null, default)).Success);
        Assert.True(Gateway.Get("a").Blocked);
        var enabled = Config.With("sync.auto_remove_retired_models", true);
        enabled.Save();
        var manager = new Manager(enabled, Api);
        Gateway.Calls.Clear();
        Gateway.Stale = true;
        Assert.DoesNotContain("remove", Assert.Single(await manager.Sync(true, null, default)).Result);
        Gateway.Stale = false;
        var preview = await manager.Sync(true, null, default);
        Assert.Contains("remove permanently", Assert.Single(preview).Result);
        Assert.Contains(Tui.SyncLines(preview, true), line => line.Contains("Permanent removals"));
        Assert.Empty(Gateway.Writes);
        Gateway.Models[0]!["retires_on"] = "2099-01-01";
        Assert.False(Assert.Single(await manager.Sync(false, null, default, preview)).Success);
        Assert.Empty(Gateway.Writes);
        Gateway.Models[0]!["retires_on"] = "2000-01-01";
        var applied = Assert.Single(await manager.Sync(false, null, default, preview));
        Assert.True(applied.Success, applied.Result);
        Assert.Equal("POST /model/delete", Assert.Single(Gateway.Writes));
        Assert.False(Gateway.Rows.ContainsKey("a"));
        Assert.False(Gateway.Get("sibling").Blocked);
        Assert.Contains("openference", Gateway.Credentials);
        Assert.Empty(State.Load(enabled).Pending);
    }

    [Fact]
    public async Task RemovalOptInNeverDeletesOnPromotionExpiryOrDisappearance()
    {
        var enabled = Config.With("sync.auto_remove_retired_models", true);
        enabled.Save();
        var manager = new Manager(enabled, Api);
        Openference("a", "Test-Free");
        var model = Gateway.Models[0]!.AsObject();
        model.Remove("retires_on");
        model["is_free"] = true;
        model["free_until"] = "2001-01-01";
        model["pricing"] = new JsonObject { ["prompt"] = "0", ["completion"] = "0" };
        Assert.True(Assert.Single(await manager.Sync(false, null, default)).Success);
        Assert.True(Gateway.Get("a").Blocked);
        Gateway.Models = new JsonArray(FakeGateway.Item("other"));
        await manager.Sync(false, null, default);
        Assert.True(Gateway.Rows.ContainsKey("a"));
        Assert.DoesNotContain("POST /model/delete", Gateway.Writes);
    }
}
