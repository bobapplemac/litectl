using System.Text.Json;
using System.Text.Json.Nodes;

namespace Litectl.Tests;

public class OpenUncensoredTests : ManagerTests
{
    private const string Id = "openuncensored";
    private const string Route = "example-uncensored";
    private static object Host(string name, bool tools, string status = "online", bool configured = true) =>
        new { name, status, configured, supports_tools = tools, supports_streaming = true,
            pricing = new { known = true, input_per_mtok = 1, output_per_mtok = 2 } };
    private static JsonObject Entry(bool available, params object[] providers) =>
        JsonSerializer.SerializeToNode(new { id = Route, available, providers })!.AsObject();

    private void Setup(JsonObject listing, JsonObject detail, bool stale = false)
    {
        Gateway.Add("a", credential: Id);
        Gateway.Credentials.Add(Id);
        Gateway.Params("a")["model"] = Route;
        Gateway.Params("a")["custom_llm_provider"] = "custom_openai";
        Gateway.Params("a")["api_base"] = "https://api.openuncensored.com/v1";
        Gateway.Models = new JsonArray(listing);
        Gateway.Instead = request =>
        {
            if (request.RequestUri!.AbsolutePath != "/v1/models/" + Route) return null;
            var response = FakeGateway.Json(detail);
            if (stale) response.Headers.Age = TimeSpan.FromMinutes(2);
            return response;
        };
    }

    [Fact]
    public async Task MixedHostsUseToolsAndNeverInferEffort()
    {
        var row = Entry(true, Host("a", false), Host("b", true, "offline"));
        Setup(row, row);
        var outcome = Assert.Single(await Manager.Sync(false, null, default));
        Assert.True(outcome.Success, outcome.Result);
        var info = Gateway.Get("a").Info;
        Assert.True(info.GetProperty("supports_function_calling").GetBoolean());
        Assert.True(info.GetProperty("supports_tool_choice").GetBoolean());
        Assert.Equal(["stream", "tool_choice", "tools"], Metadata.Strings(info.GetProperty(SupportedParameters.Field)));
        Assert.False(info.TryGetProperty("reasoning_effort_levels", out _));
        Assert.False(Gateway.Get("a").Blocked);
    }

    [Fact]
    public void ThinkingHasNoEffortSelectorAndIgnoresUnconfiguredTools()
    {
        var row = Entry(true, Host("a", false), Host("b", true, configured: false));
        row["id"] = Route + "-thinking";
        var provider = ProviderFiles.BuiltIns()[Id].Definition;
        var model = Catalog.Normalize(provider, JsonSerializer.SerializeToElement(new { data = new[] { row } })).Models.Single();
        var exact = OpenUncensored.Details(model, JsonSerializer.SerializeToElement(row), true);
        var fields = Changes.Build(null, null, exact).Desired;
        Assert.True(fields["supports_reasoning"].GetBoolean());
        Assert.Empty(Metadata.Strings(fields["reasoning_effort_levels"]));
        Assert.False(fields["supports_function_calling"].GetBoolean());
        Assert.Equal(["stream"], Metadata.Strings(fields[SupportedParameters.Field]));
    }

    [Fact]
    public async Task ConfirmedOutageBlocksThenRecoversOnlyOnVerifiedReturn()
    {
        var row = Entry(false, Host("a", true, "offline"));
        Setup(row, row);
        var settings = Config.With("sync.auto_remove_retired_models", true);
        settings.Save();
        var manager = new Manager(settings, Api);
        var preview = await manager.Sync(true, null, default);
        Assert.Contains("disable", Assert.Single(preview).Result);
        Assert.Empty(Gateway.Writes);
        Assert.True(Assert.Single(await manager.Sync(false, null, default, preview)).Success);
        Assert.True(Gateway.Get("a").Blocked);
        Assert.Equal("PATCH /model/a/update", Assert.Single(Gateway.Writes));
        await manager.Sync(false, null, default);
        Assert.True(Gateway.Get("a").Info.GetProperty("supports_function_calling").GetBoolean());
        row["available"] = true;
        row["providers"]![0]!["status"] = "online";
        var recovery = await manager.Sync(true, null, default);
        Assert.StartsWith("enable", Assert.Single(recovery).Result);
        Assert.True(Gateway.Get("a").Blocked);
        Assert.NotNull(Bind("a").History!.OutageBlockedAt);
        Gateway.Calls.Clear();
        Assert.True(Assert.Single(await manager.Sync(false, null, default, recovery)).Success);
        Assert.False(Gateway.Get("a").Blocked);
        Assert.Equal(["blocked"], Gateway.LastPatchFields);
        Assert.Null(Bind("a").History!.OutageBlockedAt);
        Assert.False(Bind("a").History!.AutoBlocked);
        await manager.Sync(false, null, default);
        Assert.Single(Gateway.Writes);
    }

    [Theory]
    [InlineData("cached-list")]
    [InlineData("cached-detail")]
    [InlineData("wrong-id")]
    [InlineData("mixed")]
    [InlineData("empty")]
    [InlineData("off")]
    [InlineData("missing-status")]
    public async Task InconclusiveOrDisabledNeverBlocks(string condition)
    {
        var listing = Entry(false, Host("a", true, "offline"));
        var detail = listing.DeepClone().AsObject();
        if (condition == "mixed") detail["providers"]!.AsArray().Add(JsonSerializer.SerializeToNode(Host("b", true, "degraded")));
        if (condition == "empty") detail["providers"] = new JsonArray();
        if (condition == "wrong-id") detail["id"] = "sibling";
        if (condition == "missing-status") detail["providers"]![0]!.AsObject().Remove("status");
        Gateway.Stale = condition == "cached-list";
        Setup(listing, detail, condition == "cached-detail");
        var settings = Config.With("sync.auto_disable_missing_models", condition != "off");
        settings.Save();
        var result = Assert.Single(await new Manager(settings, Api).Sync(false, null, default));
        Assert.True(result.Success, result.Result);
        Assert.False(Gateway.Get("a").Blocked);
    }

    private async Task<JsonObject> Outage()
    {
        var row = Entry(false, Host("a", true, "offline"));
        Setup(row, row);
        Assert.True(Assert.Single(await Manager.Sync(false, null, default)).Success);
        Assert.True(Gateway.Get("a").Blocked);
        Assert.NotNull(Bind("a").History!.OutageBlockedAt);
        row["available"] = true;
        row["providers"]![0]!["status"] = "online";
        Gateway.Calls.Clear();
        return row;
    }

    [Fact]
    public async Task KeepDisabledRevokesOwnershipAndInvalidatesPreviewWithoutGatewayWrite()
    {
        await Outage();
        var expected = Bind("a");
        var preview = await Manager.Sync(true, null, default);
        await Manager.KeepDisabled(expected, default);
        Assert.Empty(Gateway.Writes);
        Assert.Null(Bind("a").History!.OutageBlockedAt);
        await Assert.ThrowsAsync<ConfigurationError>(() => Manager.KeepDisabled(expected, default));
        Assert.False(Assert.Single(await Manager.Sync(false, null, default, preview)).Success);
        Assert.True(Assert.Single(await Manager.Sync(false, null, default)).Success);
        Assert.True(Gateway.Get("a").Blocked);
        Assert.True(Bind("a").Included);
    }

    [Theory]
    [InlineData("manual")]
    [InlineData("legacy-auto")]
    public async Task ExistingBlocksNeverBecomeOwned(string reason)
    {
        var row = Entry(false, Host("a", true, "offline"));
        Setup(row, row);
        Gateway.Info("a")["blocked"] = true;
        await Manager.Sync(false, null, default);
        if (reason == "legacy-auto")
        {
            var state = State.Load(Config);
            state.Deployments["a"] = state.Deployments["a"] with { AutoBlocked = true };
            state.Save(Config);
        }
        await Manager.Sync(false, null, default);
        row["available"] = true;
        row["providers"]![0]!["status"] = "online";
        await Manager.Sync(false, null, default);
        Assert.True(Gateway.Get("a").Blocked);
        Assert.Null(Bind("a").History!.OutageBlockedAt);
    }

    [Theory]
    [InlineData("degraded")]
    [InlineData("stale")]
    [InlineData("stale-detail")]
    [InlineData("different-host-status")]
    [InlineData("credential")]
    [InlineData("route")]
    [InlineData("excluded")]
    [InlineData("off")]
    [InlineData("paused")]
    [InlineData("no-configured")]
    public async Task RecoveryRequiresFreshAgreementAndUnchangedEligibleRoute(string reason)
    {
        var row = await Outage();
        var manager = Manager;
        switch (reason)
        {
            case "degraded": row["providers"]![0]!["status"] = "degraded"; break;
            case "no-configured": row["providers"]![0]!["configured"] = false; break;
            case "stale": Gateway.Stale = true; break;
            case "stale-detail":
                Gateway.Instead = request =>
                {
                    if (request.RequestUri!.AbsolutePath != "/v1/models/" + Route) return null;
                    var stale = FakeGateway.Json(row);
                    stale.Headers.Age = TimeSpan.FromMinutes(2);
                    return stale;
                };
                break;
            case "different-host-status":
                Gateway.Models = new JsonArray(Entry(false, Host("a", true, "offline")));
                break;
            case "credential": Gateway.Params("a")["litellm_credential_name"] = "other"; break;
            case "route": Gateway.Params("a")["model"] = "other"; break;
            case "excluded": await Manager.SetSync(Bind("a"), false, default); break;
            case "paused":
                await Manager.Connect(await Manager.Connection(Id, Id, ConnectionAction.Pause, default), null, default);
                break;
            case "off":
                var settings = Config.With("sync.auto_disable_missing_models", false);
                settings.Save();
                manager = new Manager(settings, Api);
                break;
        }
        await manager.Sync(false, null, default);
        Assert.True(Gateway.Get("a").Blocked);
    }

    [Fact]
    public async Task ManualEnableThenDisableCannotInheritRecovery()
    {
        await Outage();
        await Act(new(ActionKind.Enable, "a"));
        await Act(new(ActionKind.Disable, "a"));
        await Manager.Sync(false, null, default);
        Assert.True(Gateway.Get("a").Blocked);
        Assert.Null(Bind("a").History!.OutageBlockedAt);
    }

    [Fact]
    public async Task ObservedExternalEnableRevokesOwnershipEvenOnFailedCatalogRead()
    {
        await Outage();
        Gateway.Info("a")["blocked"] = false;
        Gateway.DenyCatalog = true;
        Assert.False(Assert.Single(await Manager.Sync(false, null, default)).Success);
        Gateway.Info("a")["blocked"] = true;
        Gateway.DenyCatalog = false;
        await Manager.Sync(false, null, default);
        Assert.True(Gateway.Get("a").Blocked);
        Assert.Null(Bind("a").History!.OutageBlockedAt);
    }

    [Fact]
    public async Task LostEnableResponseRequiresVerificationAndNoReplay()
    {
        await Outage();
        Gateway.LoseReply = true;
        Assert.False(Assert.Single(await Manager.Sync(false, null, default)).Success);
        Gateway.LoseReply = false;
        var pending = State.Load(Config).Pending["a"];
        Assert.Equal(ActionKind.OutageRecover, pending.Action);
        await Manager.Recover("a", pending, false, default);
        Assert.Null(Bind("a").History!.OutageBlockedAt);
        Assert.Single(Gateway.Writes);
    }
}
