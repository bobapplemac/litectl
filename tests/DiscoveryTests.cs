using System.Text.Json;

namespace Litectl.Tests;

public class DiscoveryTests : Temporary
{
    private static readonly ProviderFiles Files = new(ProviderFiles.BuiltIns(), [], false);
    private static Manifest Manifest => Files.Providers["openrouter"];

    [Fact]
    public async Task DiscoveryIncludesRecognizedRowsWithoutWritesOrSecretLeakage()
    {
        using var gateway = new FakeGateway { DenyListing = true };
        gateway.Add("test");
        using var client = ModelApi.OpenClient(gateway);
        var api = new ModelApi(client, Config, _ => null);
        var found = await api.Discover(["openrouter", "no/name"], default);
        Assert.Equal(Access.Denied, found.Listing);
        Assert.Equal(Access.Verified, found.Status("openrouter"));
        Assert.Equal(Access.Missing, found.Status("no/name"));
        Assert.DoesNotContain("ignored-secret", JsonSerializer.Serialize(found));
        gateway.DenyLookup = true;
        Assert.Equal(Access.Denied, (await api.Lookup("openrouter", default)).Status);
        var rows = await api.Inventory(default);
        var state = State.Load(Config);
        Assert.Equal(SyncStatus.Included, new Routes(Files, state).Bind(Assert.Single(rows)).Status);
        Assert.Empty(state.Deployments);
        Assert.Empty(Directory.GetFileSystemEntries(Folder));
        Assert.Empty(gateway.Writes);
    }

    [Fact]
    public async Task CacheStoresOnlyApprovedDataAndCannotEstablishCompleteness()
    {
        using var gateway = new FakeGateway();
        using var client = ModelApi.OpenClient(gateway);
        var api = new ModelApi(client, Config, _ => null);
        var cache = new BrowseCache(Config, api);
        Assert.True((await api.Catalog(Manifest.Definition, default)).HasCompleteEnvelope);
        var fresh = await cache.Refresh(Manifest, default);
        Assert.False(fresh.Data!.HasCompleteEnvelope);
        Assert.False(cache.Catalog(Manifest).Stale(Config));
        Assert.Null(cache.Catalog(Manifest with { Unresolved = "different" }).Data);
        Assert.NotEmpty((await cache.RefreshNames(default)).Data!.Models);
        Assert.NotNull((await cache.Repository("org/weights", false, default)).Data);
        gateway.DenyCatalog = true;
        var stale = await cache.Refresh(Manifest, default);
        Assert.NotNull(stale.Error);
        Assert.Equal(fresh.Fetched, stale.Fetched);
        Assert.True(stale.Data!.ObservedIds.SetEquals(fresh.Data.ObservedIds));
        Assert.Empty(State.Load(Config).Deployments);
        foreach (var file in Directory.GetFiles(Config.Cache))
        {
            Assert.DoesNotContain("secret-", File.ReadAllText(file));
            Assert.DoesNotContain("synthetic-management", File.ReadAllText(file));
        }
    }

    [Fact]
    public async Task MalformedCacheIsDisposableEvenWhenSourceIsDown()
    {
        using var gateway = new FakeGateway();
        using var client = ModelApi.OpenClient(gateway);
        var cache = new BrowseCache(Config, new ModelApi(client, Config, _ => null));
        await cache.RefreshNames(default);
        await cache.Refresh(Manifest, default);
        foreach (var path in Directory.EnumerateFiles(Config.Cache, "*.json"))
        {
            var entry = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
            entry["value"]!["models"]!.AsArray().Add(null);
            File.WriteAllText(path, entry.ToJsonString());
        }
        Assert.Null(cache.Names().Data);
        Assert.NotNull(cache.Names().Error);
        Assert.Null(cache.Catalog(Manifest).Data);
        gateway.DenyCatalog = true;
        Assert.Null((await cache.Refresh(Manifest, default)).Data);
        gateway.DenyCatalog = false;
        Assert.NotNull((await cache.Refresh(Manifest, default)).Data);
        Assert.NotNull(cache.Catalog(Manifest).Data);
        Assert.Empty(gateway.Writes);
    }

    [Fact]
    public async Task NeverForwardTheManagementSecret()
    {
        using var gateway = new FakeGateway();
        using var client = ModelApi.OpenClient(gateway);
        var api = new ModelApi(client, Config, _ => "synthetic-management");
        var p = Manifest.Definition;
        var bad = p with { Catalog = p.Catalog with { Authentication = new("bearer", "environment", "${CATALOG}") } };
        await Assert.ThrowsAsync<ConfigurationError>(() => api.Catalog(bad, default));
        Assert.Empty(gateway.Calls);
    }

    [Fact]
    public void SyncHistorySurvivesRenamingButNeverTransfers()
    {
        using var gateway = new FakeGateway();
        var row = gateway.Add("a");
        var state = State.Empty(Config);
        state.Deployments.Add("a", new("openrouter", FakeGateway.Route, "openrouter", Routes.Fingerprint(row),
            new(FakeGateway.Route, "Example"), DateTimeOffset.UtcNow));
        state.Save(Config);
        var saved = State.Load(Config);
        var routes = new Routes(Files, saved);
        Assert.Equal(SyncStatus.Included, routes.Bind(row with { Alias = "Renamed" }).Status);
        Assert.Equal(SyncStatus.Included, routes.Bind(row with { Id = "b" }).Status);
        Assert.Null(routes.Bind(row with { Id = "b" }).History);
        Assert.Equal(SyncStatus.Review, routes.Bind(row with { Model = "other" }).Status);
        gateway.Params("a")["litellm_credential_name"] = "another";
        Assert.Equal(SyncStatus.Review, routes.Bind(gateway.Get("a")).Status);
        gateway.Params("a")["litellm_credential_name"] = "openrouter";
        gateway.Info("a")["team_id"] = "team";
        Assert.Equal(SyncStatus.Unsupported, routes.Bind(gateway.Get("a")).Status);
        Assert.Empty(State.Load(Config.With("litellm.base_url", "http://localhost:4001")).Deployments);
        File.WriteAllText(Config.StateFile, "{}");
        Assert.Throws<ConfigurationError>(() => State.Load(Config));
    }

    [Theory]
    [InlineData("openrouter", "lab/model", "openrouter")]
    [InlineData("aiml", "lab/model", "aimlapi")]
    [InlineData(null, "aiml/lab/model", "aimlapi")]
    [InlineData("custom_openai", "lab/model", null)]
    [InlineData(null, "custom_openai/lab/model", null)]
    [InlineData(null, "lab/model", null)]
    public void DistinctNativeAdaptersWorkWithoutAnAssociatedCredential(string? adapter, string model, string? expected)
    {
        using var gateway = new FakeGateway();
        gateway.Add("a");
        var parameters = gateway.Params("a");
        parameters.Remove("api_base");
        parameters.Remove("litellm_credential_name");
        parameters["model"] = model;
        parameters["custom_llm_provider"] = adapter;
        var binding = new Routes(Files, State.Load(Config)).Bind(gateway.Get("a"));
        Assert.Equal(expected, binding.Provider?.Id);
        Assert.Equal(expected != null, binding.Included);
    }

    [Fact]
    public void MetadataOnlyForExactOfferings()
    {
        using var gateway = new FakeGateway();
        gateway.Add("test");
        gateway.Info("test")["input_cost_per_token"] = 0;
        var row = gateway.Get("test");
        var model = Catalog.Normalize(Manifest.Definition, JsonSerializer.SerializeToElement(new { data = gateway.Models })).Models[0];
        var plan = Changes.Build(row, new(FakeGateway.Route, "Title"), model);
        Assert.Contains(plan.Delta, x => x.Field == "supports_vision" && !x.After.GetBoolean());
        Assert.Contains(plan.Delta, x => x.Field == "reasoning_effort_levels" && x.After.GetArrayLength() == 0);
        Assert.Contains(plan.Delta, x => x.Field == "input_cost_per_token" && x.After.GetDecimal() == 0);
        var synthetic = Changes.Build(row, new(FakeGateway.Route + ":floor", "Title (Floor)"), null);
        Assert.Equal("display_name", Assert.Single(synthetic.Delta).Field);
        Assert.DoesNotContain(Changes.Build(row, new(FakeGateway.Route, "Title"), model with { Expiry = "2001-01-01" }).Delta, x => x.Billing);
        Assert.True(Changes.Equal(JsonSerializer.SerializeToElement(new[] { "low", "max" }),
            JsonSerializer.SerializeToElement(new[] { "max", "low" }), "reasoning_effort_levels"));
    }
}
