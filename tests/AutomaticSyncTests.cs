using System.Net;
using System.Text.Json.Nodes;

namespace Litectl.Tests;

public class AutomaticSyncTests : ManagerTests
{
    private protected override Settings Config => base.Config.With("sync.missing_model_confirmations", 2);

    [Fact]
    public async Task FreshInventoryIsTheDefaultAndSyncDoesNotRename()
    {
        var row = Gateway.Add("gui", "My existing alias");
        Assert.True(Bind("gui").Included);
        Assert.Null(Bind("gui").History);
        var preview = Assert.Single(await Manager.Sync(true, null, default));
        Assert.True(preview.Success);
        Assert.Contains(preview.Changes!, f => f.Field == "display_name");
        Assert.Contains(preview.Changes!, f => f.Field == "max_input_tokens");
        Assert.Empty(Gateway.Writes);
        Assert.False(File.Exists(Config.StateFile));
        Assert.True(Changes.Same(row, Gateway.Get("gui")));

        var applied = Assert.Single(await Manager.Sync(false, null, default, [preview]));
        Assert.True(applied.Success, applied.Result);
        Assert.Equal("My existing alias", Gateway.Get("gui").Alias);
        Assert.Equal("DeepSeek V4.1 Flash 1017 · OpenRouter", Deployment.Text(Gateway.Get("gui").Info, "display_name"));
        Assert.Single(State.Load(Config).Deployments);
        Assert.NotNull(Bind("gui").History?.Presence);
        Assert.Equal("PATCH /model/gui/update", Assert.Single(Gateway.Writes));
        Gateway.Calls.Clear();

        Gateway.Add("later", "another", FakeGateway.Unrelated);
        var second = await Manager.Sync(false, null, default);
        Assert.Equal(2, second.Length);
        Assert.All(second, r => Assert.True(r.Success, r.Result));
        Assert.Single(Gateway.Calls, c => c.StartsWith("GET /api/v1/models?_="));
        Assert.Equal("PATCH /model/later/update", Assert.Single(Gateway.Writes));
    }

    [Fact]
    public async Task ExclusionIsLocalSurvivesReloadAndClearsAllAbsences()
    {
        Gateway.Add("a");
        await Manager.Sync(false, null, default);
        Gateway.Models.RemoveAt(0);
        Assert.Equal(1, Assert.Single(await Manager.Sync(false, null, default)).Absences);
        Gateway.Calls.Clear();
        var saved = Gateway.Get("a");
        await Manager.SetSync(Bind("a"), false, default);
        Assert.True(Changes.Same(saved, Gateway.Get("a")));
        Assert.Empty(State.Load(Config).Deployments);
        Assert.Single(State.Load(Config).Exclusions);
        Assert.Contains("1 excluded", Manager.Status().Summary);
        Assert.Empty(await new Manager(Config, Api).Sync(false, null, default));
        Assert.False(Assert.Single(await Manager.Sync(true, new HashSet<string> { "a" }, default)).Success);
        Assert.Empty(Gateway.Writes);
        Assert.DoesNotContain(Gateway.Calls, c => c.Contains("/api/v1/models"));
        Assert.False(Gateway.Get("a").Blocked);

        var excluded = Bind("a");
        Gateway.Rows["a"]["model_name"] = "Manual alias";
        await Assert.ThrowsAsync<ConfigurationError>(() => Manager.SetSync(excluded, true, default));
        Assert.Equal(SyncStatus.Excluded, Bind("a").Status);
        await Manager.SetSync(Bind("a"), true, default);
        Assert.True(Bind("a").Included);
        Assert.Equal(0, Assert.Single(await Manager.Sync(false, null, default)).Absences);
        Assert.Empty(Gateway.Writes);
        Gateway.Models.Add(FakeGateway.Item(FakeGateway.Route));
        Gateway.Info("a")["supports_vision"] = true;
        Assert.True(Assert.Single(await Manager.Sync(false, null, default)).Success);
        Assert.False(Deployment.Boolean(Gateway.Get("a").Info, "supports_vision"));
        Assert.Equal("Manual alias", Gateway.Get("a").Alias);
    }

    [Fact]
    public async Task ExcludedSiblingAndUnknownProviderNeverReceiveMetadata()
    {
        Gateway.Add("a", "same");
        var excluded = Gateway.Add("b", "same");
        await Manager.SetSync(Bind("b"), false, default);
        Gateway.Add("another", "same", "unrelated/model", "other");
        Gateway.Params("another")["api_base"] = "https://elsewhere.example/v1";
        var unknown = Gateway.Get("another");
        Assert.Equal(SyncStatus.Unsupported, Bind("another").Status);
        Assert.Equal("a", Assert.Single(await Manager.Sync(false, null, default)).Target);
        Assert.True(Changes.Same(unknown, Gateway.Get("another")));
        Assert.True(Changes.Same(excluded, Gateway.Get("b")));
        Assert.Equal("PATCH /model/a/update", Assert.Single(Gateway.Writes));
        Gateway.Rows["a"]["model_name"] = "Changed";
        Gateway.Info("b")["max_input_tokens"] = 10;
        await Manager.Sync(false, null, default);
        Assert.Equal(10, Gateway.Info("b")["max_input_tokens"]!.GetValue<int>());
        Assert.Single(Gateway.Writes);
    }

    [Fact]
    public async Task UnknownTitlesAndRegistryOutageDoNotBlockExactProviderFacts()
    {
        File.Delete(Path.Combine(Config.Cache, "models.dev.json"));
        Gateway.Instead = r => r.RequestUri!.Host == "models.dev"
            ? FakeGateway.Json(new { }, HttpStatusCode.Forbidden) : null;
        Gateway.Add("a", "custom");
        Gateway.Info("a")["display_name"] = "Leave this alone";
        var item = Assert.Single(await Manager.Sync(false, null, default));
        Assert.True(item.Success, item.Result);
        Assert.Equal(8192, Gateway.Info("a")["max_input_tokens"]!.GetValue<int>());
        Assert.Equal("Leave this alone", Deployment.Text(Gateway.Get("a").Info, "display_name"));
        Assert.Null(Bind("a").History!.Name);
        Assert.Contains(item.Notes!, n => n.Contains("No confirmed title"));
        Assert.Equal("custom", Gateway.Get("a").Alias);
        Gateway.Instead = null;
        var preview = Assert.Single(await Manager.Sync(true, null, default));
        Assert.Equal("display_name", Assert.Single(preview.Changes!).Field);
        Assert.False(File.Exists(Path.Combine(Config.Cache, "models.dev.json")));
    }

    [Fact]
    public async Task ActiveRouteChangeInvalidatesFirstSyncPreviewEvenWithIdenticalFacts()
    {
        Gateway.Add("a");
        var preview = await Manager.Sync(true, null, default);
        Gateway.Params("a")["litellm_credential_name"] = "alternative";
        Assert.False(Assert.Single(await Manager.Sync(false, null, default, preview)).Success);
        Assert.Empty(Gateway.Writes);
        Assert.Empty(State.Load(Config).Deployments);
    }

    [Fact]
    public async Task PreviewCannotIncludeAnExcludedOrNewlyDiscoveredDeployment()
    {
        Gateway.Add("a");
        var preview = await Manager.Sync(true, new HashSet<string> { "a" }, default);
        await Manager.SetSync(Bind("a"), false, default);
        Gateway.Add("b", "b");
        var result = await Manager.Sync(false, new HashSet<string> { "a" }, default, preview);
        Assert.False(Assert.Single(result).Success);
        Assert.Empty(Gateway.Writes);
        Assert.Equal(SyncStatus.Excluded, Bind("a").Status);
        Assert.Null(Bind("b").History);
    }

    [Fact]
    public async Task FailedInitialPatchCannotBeRepeatedWithoutReview()
    {
        Gateway.Add("a");
        Gateway.LoseReply = true;
        Assert.False(Assert.Single(await Manager.Sync(false, null, default)).Success);
        Gateway.LoseReply = false;
        var pending = Assert.Single(State.Load(Config).Pending);
        Assert.Equal(SyncStatus.Review, Bind("a").Status);
        Assert.False(Assert.Single(await Manager.Sync(false, null, default)).Success);
        Assert.Single(Gateway.Writes);
        await Manager.Recover(pending.Key, pending.Value, false, default);
        Assert.True(Bind("a").Included);
        Assert.Empty(Assert.Single(await Manager.Sync(false, null, default)).Changes!);
        Assert.Single(Gateway.Writes);
    }

    [Fact]
    public async Task VersionOneIsReadableWithoutMutatingItAndUpgradesOnCommit()
    {
        Gateway.Add("a");
        await Act(new(ActionKind.Rename, "a"));
        string stateFile = Config.StateFile;
        var json = JsonNode.Parse(File.ReadAllText(stateFile))!.AsObject();
        json["version"] = 1;
        json.Remove("exclusions");
        File.WriteAllText(stateFile, json.ToJsonString());
        var before = File.ReadAllBytes(stateFile);
        Assert.True(Assert.Single(await Manager.Sync(true, null, default)).Success);
        Assert.Equal(before, File.ReadAllBytes(stateFile));
        Assert.Single(State.Load(Config).Decisions);
        await Manager.SetSync(Bind("a"), false, default);
        var upgraded = JsonNode.Parse(File.ReadAllText(stateFile))!.AsObject();
        Assert.Equal(2, upgraded["version"]!.GetValue<int>());
        Assert.Single(upgraded["exclusions"]!.AsObject());
        Assert.Single(State.Load(Config).Decisions);

        // A partially restored v2 file must never silently enable every deployment.
        upgraded.Remove("exclusions");
        File.WriteAllText(stateFile, upgraded.ToJsonString());
        await Assert.ThrowsAsync<ConfigurationError>(() => Manager.Sync(false, null, default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedFirstBetaWritesAreVerifiedWithoutBeingRepeated(bool block)
    {
        Gateway.Add("a");
        if (block)
        {
            await Manager.Sync(false, null, default);
            Gateway.Add("sibling");
        }
        var plan = await Preview(new(block ? ActionKind.Disable : ActionKind.Rename, "a"));
        Gateway.LoseReply = true;
        Assert.False(Assert.Single(await Manager.Commit([plan], default)).Success);
        var file = Config.StateFile;
        var json = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        json["version"] = 1;
        json.Remove("exclusions");
        var pending = json["pending"]!["a"]!.AsObject();
        Assert.NotNull(pending["owner"]);
        pending.Remove("fingerprint");
        if (block) pending["siblings"]!["sibling"] = Routes.LegacySibling(Gateway.Get("sibling"));
        else pending["action"] = "Adopt";
        File.WriteAllText(file, json.ToJsonString());
        Gateway.Calls.Clear();
        var saved = State.Load(Config).Pending["a"];
        Assert.Equal(block ? ActionKind.Disable : ActionKind.LegacyAdopt, saved.Action);
        Assert.Equal(SyncStatus.Review, Bind("a").Status);
        await Manager.Recover("a", saved, false, default);
        Assert.Empty(Gateway.Writes);
        Assert.Empty(State.Load(Config).Pending);
        Assert.True(Bind("a").Included);
        Assert.Equal(block, Gateway.Get("a").Blocked);
        Assert.Equal("DeepSeek V4.1 Flash 1017", Bind("a").History!.Name!.Title);
    }

    [Fact]
    public async Task ExclusionsSurviveProviderReconnectAndNewDeploymentsFollowTheDefault()
    {
        Gateway.Add("a");
        Gateway.Add("b", "b");
        await Manager.SetSync(Bind("a"), false, default);
        var disconnect = await Manager.Connection("openrouter", "openrouter", ConnectionAction.Pause, default);
        Assert.Equal(2, disconnect.Affected.Length);
        Assert.All(await Manager.Connect(disconnect, null, default), r => Assert.True(r.Success));
        Gateway.Add("c", "c");
        Assert.Empty(await Manager.Sync(false, null, default));
        var link = await Manager.Connection("openrouter", "openrouter", ConnectionAction.Resume, default);
        await Manager.Connect(link, null, default);
        var result = await Manager.Sync(false, null, default);
        Assert.Equal(["b", "c"], result.Select(r => r.Target).Order().ToArray());
        Assert.Equal(SyncStatus.Excluded, Bind("a").Status);
    }
    [Fact]
    public async Task PreexistingSelectableRouteGetsOnlyItsOwnTitle()
    {
        Gateway.Add("a", "Discount", FakeGateway.Route + ":floor");
        var result = Assert.Single(await Manager.Sync(false, null, default));
        Assert.True(result.Success, result.Result);
        var change = Assert.Single(result.Changes!);
        Assert.Equal("display_name", change.Field);
        Assert.Equal("DeepSeek V4.1 Flash 1017 (Floor) · OpenRouter", change.After.GetString());
        Assert.Equal("Discount", Gateway.Get("a").Alias);
        Assert.Null(Bind("a").History!.Presence);
    }

    [Fact]
    public async Task SavedTitleSurvivesReinclusionDuringRegistryOutage()
    {
        Gateway.Add("a");
        var name = new ModelName("lab/edited", "Edited title", true);
        await Act(new(ActionKind.Rename, "a", Name: name));
        await Manager.SetSync(Bind("a"), false, default);
        Gateway.Info("a")["display_name"] = "External";
        File.Delete(Path.Combine(Config.Cache, "models.dev.json"));
        Gateway.Instead = r => r.RequestUri!.Host == "models.dev"
            ? FakeGateway.Json(new { }, HttpStatusCode.Forbidden) : null;
        await Manager.SetSync(Bind("a"), true, default);
        var result = Assert.Single(await Manager.Sync(false, null, default));
        Assert.True(result.Success, result.Result);
        Assert.Equal("Edited title · OpenRouter", Deployment.Text(Gateway.Get("a").Info, "display_name"));
    }

    [Fact]
    public async Task ChangedRouteCanBeReviewedBeforeCronAndRequiresExplicitInclusion()
    {
        Gateway.Add("a");
        await Manager.Sync(false, null, default);
        var active = Bind("a");
        await Assert.ThrowsAsync<ConfigurationError>(() => Manager.ResetHistory("a", active.History!, active.Row, default));
        Gateway.Params("a")["model"] = "openrouter/" + FakeGateway.Unrelated;
        var changed = Bind("a");
        Assert.Equal(SyncStatus.Review, changed.Status);
        await Manager.ResetHistory("a", changed.History!, changed.Row, default);
        Assert.Equal(SyncStatus.Excluded, Bind("a").Status);
        Gateway.Calls.Clear();
        Assert.Empty(await Manager.Sync(false, null, default));
        Assert.Empty(Gateway.Writes);
        await Manager.SetSync(Bind("a"), true, default);
        Assert.True(Assert.Single(await Manager.Sync(false, null, default)).Success);
        Assert.Equal(FakeGateway.Unrelated, Bind("a").History!.Route);
    }

    [Fact]
    public async Task FreshBlockPreviewRequiredWhenASiblingAppears()
    {
        Gateway.Add("a");
        await Manager.Sync(false, null, default);
        Gateway.Models.RemoveAt(0);
        await Manager.Sync(false, null, default);
        HashSet<string> ids = ["a"];
        var approved = await Manager.Sync(true, ids, default);
        Assert.Contains("disable", Assert.Single(approved).Result);
        Gateway.Add("sibling");
        Gateway.Calls.Clear();
        Assert.False(Assert.Single(await Manager.Sync(false, ids, default, approved)).Success);
        Assert.False(Gateway.Get("a").Blocked);
        Assert.Empty(Gateway.Writes);
    }
}
