using System.Text.Json;
using System.Text.Json.Nodes;

namespace Litectl.Tests;

public class SyncTests : ManagerTests
{
    private protected override Settings Config => base.Config.With("sync.missing_model_confirmations", 2);

    private async Task<Outcome> Sync(bool dry = false) => Assert.Single(await Manager.Sync(dry, null, default));
    private async Task Start()
    {
        Gateway.Add("a");
        await Act(new(ActionKind.Rename, "a"));
        Gateway.Calls.Clear();
    }

    [Fact]
    public async Task RestoreKnownDifferencesButPreserveUnknownsAndPublicAlias()
    {
        await Start();
        Gateway.Rows["a"]["model_name"] = "Manual rename";
        Gateway.Info("a")["display_name"] = "Manual title";
        Gateway.Info("a")["supports_vision"] = true;
        Gateway.Info("a")["supports_response_schema"] = true;
        Gateway.Info("a").Remove("max_input_tokens");
        Gateway.Params("a").Remove("input_cost_per_token");
        Gateway.Info("a")["input_cost_per_token"] = 0;
        Gateway.Info("a")["reasoning_effort_levels"] = new JsonArray("low");
        var applied = await Sync();
        Assert.True(applied.Success, applied.Result);
        Assert.Single(Gateway.Writes);
        var row = Gateway.Get("a");
        Assert.Equal("Manual rename", row.Alias);
        Assert.Equal("DeepSeek V4.1 Flash 1017 · OpenRouter", Deployment.Text(row.Info, "display_name"));
        Assert.False(Deployment.Boolean(row.Info, "supports_vision"));
        Assert.True(Deployment.Boolean(row.Info, "supports_response_schema"));
        Assert.Equal(8192, row.Info.GetProperty("max_input_tokens").GetInt32());
        Assert.Equal(0m, row.Parameters.GetProperty("input_cost_per_token").GetDecimal());
        Assert.Equal(0, row.Info.GetProperty("reasoning_effort_levels").GetArrayLength());
        Assert.Empty((await Sync()).Changes!);
        Assert.Single(Gateway.Writes);
    }

    [Fact]
    public async Task CompleteFreshDistinctAbsencesAndAutomaticReturn()
    {
        await Start();
        var sibling = Gateway.Add("sibling", Gateway.Get("a").Alias);
        await Manager.SetSync(Bind(sibling.Id), false, default);
        Assert.Equal(0, (await Sync()).Absences);
        Gateway.Models.RemoveAt(0);
        Assert.Equal(1, (await Sync()).Absences);
        Gateway.DenyCatalog = true;
        Assert.False((await Sync()).Success);
        Gateway.DenyCatalog = false;
        Gateway.Stale = true;
        Assert.Equal(1, (await Sync()).Absences);
        Gateway.Stale = false;
        Gateway.Total = 3;
        Assert.Equal(1, (await Sync()).Absences);
        Gateway.Total = null;
        string before = File.ReadAllText(Config.StateFile);
        var modified = Directory.GetFiles(Folder, "*", SearchOption.AllDirectories)
            .ToDictionary(f => f, File.GetLastWriteTimeUtc);
        var dry = await Sync(true);
        Assert.Contains("disable", dry.Result);
        Assert.Equal(2, dry.Absences);
        Assert.Empty(Gateway.Writes);
        Assert.Equal(before, File.ReadAllText(Config.StateFile));
        Assert.Equal(modified, Directory.GetFiles(Folder, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.GetLastWriteTimeUtc));
        var committed = await Sync();
        Assert.True(committed.Success, committed.Result);
        Assert.True(Gateway.Get("a").Blocked);
        Assert.True(Changes.Same(sibling, Gateway.Get("sibling")));
        Assert.True(State.Load(Config).Deployments["a"].AutoBlocked);
        Assert.True((await Sync()).Success);
        Gateway.Models.Add(FakeGateway.Item(FakeGateway.Route));
        var returned = await Sync();
        Assert.Equal("enable · Returned to catalog", returned.Result);
        Assert.False(Gateway.Get("a").Blocked);
        Assert.Equal(2, Gateway.Writes.Count);
        Assert.True(Changes.Same(sibling, Gateway.Get("sibling")));
        await Act(new(ActionKind.Disable, "a"));
        await Act(new(ActionKind.Enable, "a"));
        Gateway.Models.RemoveAt(1);
        Assert.Equal(0, (await Sync()).Absences);
        Assert.Equal(0, (await Sync()).Absences);
        Assert.False(Gateway.Get("a").Blocked);
    }

    [Fact]
    public async Task MissingWithoutPriorExactPresenceOrPolicyIsWarningOnly()
    {
        await Start();
        Gateway.Models.RemoveAt(0);
        Assert.Equal(0, (await Sync()).Absences);
        Assert.Equal(0, (await Sync()).Absences);
        Gateway.Models.Add(FakeGateway.Item(FakeGateway.Route));
        await Sync();
        Gateway.Models.RemoveAt(1);
        Assert.Equal(1, (await Sync()).Absences);
        var off = Config.With("sync.auto_disable_missing_models", false);
        off.Save();
        using var client = ModelApi.OpenClient(Gateway);
        var disabled = new Manager(off, new(client, off, _ => null));
        Assert.True(Assert.Single(await disabled.Sync(false, null, default)).Success);
        Config.Save();
        Assert.Equal(0, (await Sync()).Absences);
        Assert.Empty(Gateway.Writes);
    }

    [Fact]
    public async Task IneligibleRowResetsStreakAndRejectedContractionCannotLowerBaseline()
    {
        await Start();
        Gateway.Models.Add(FakeGateway.Item("other"));
        await Sync();
        Gateway.Models.RemoveAt(0);
        Assert.Equal(1, (await Sync()).Absences);
        var item = FakeGateway.Item(FakeGateway.Route);
        item["endpoints"] = new JsonArray("image");
        Gateway.Models.Add(item);
        Assert.Equal(0, (await Sync()).Absences);
        Gateway.Models.RemoveAt(2);
        Gateway.Models.RemoveAt(1);
        Assert.Equal(0, (await Sync()).Absences);
        Assert.Equal(0, (await Sync()).Absences);
        Assert.Equal(3, Assert.Single(State.Load(Config).Baselines).Value.Count);
        Assert.Empty(Gateway.Writes);
    }

    [Fact]
    public async Task OneFetchPerProviderAndFailureStaysLocal()
    {
        await Start();
        Gateway.Add("b", "Other", FakeGateway.Unrelated);
        await Act(new(ActionKind.Rename, "b"));
        Gateway.Info("b")["display_name"] = "Edited";
        Gateway.Params("a")["litellm_credential_name"] = "swapped";
        Gateway.Calls.Clear();
        var results = await Manager.Sync(false, null, default);
        Assert.False(results.Single(x => x.Target == "a").Success);
        Assert.True(results.Single(x => x.Target == "b").Success);
        Assert.Single(Gateway.Calls, c => c.StartsWith("GET /api/v1/models?_="));
        Assert.Equal("PATCH /model/b/update", Assert.Single(Gateway.Writes));
    }

    [Fact]
    public async Task RegistryAgreementPromotesButDisagreementRequiresApproval()
    {
        Gateway.Add("a");
        var accepted = new ModelName(FakeGateway.Route, "DeepSeek V4.1 Flash 1017", true);
        await Act(new(ActionKind.Rename, "a", Name: accepted));
        Gateway.Calls.Clear();
        await Sync();
        Assert.False(State.Load(Config).Deployments["a"].Name!.Provisional);
        Gateway.Instead = request => request.RequestUri!.Host == "models.dev"
            ? FakeGateway.Json(JsonNode.Parse(FakeGateway.Fixture("registry").Replace(accepted.Title, "Changed by registry"))!) : null;
        await new BrowseCache(Config, Api).RefreshNames(default);
        var sync = await Sync();
        Assert.Contains(sync.Notes!, n => n.Contains("Identity changed"));
        Assert.Empty(Gateway.Writes);
        var review = await Preview(new(ActionKind.Rename, "a"));
        Assert.Equal("Changed by registry", review.Offer?.Suggested?.Title);
        Assert.Equal(accepted.Title, review.History!.Name!.Title);
        await Act(new(ActionKind.Rename, "a", Name: review.Offer!.Suggested));
        Assert.Equal("Changed by registry · OpenRouter", Gateway.Info("a")["display_name"]!.GetValue<string>());
    }

    [Fact]
    public async Task ReappearingIdRemainsSuspendedUntilReviewed()
    {
        await Start();
        await Sync();
        Gateway.Rows.Remove("a");
        Assert.False((await Sync()).Success);
        var row = Gateway.Add("a");
        Assert.False((await Sync()).Success);
        Assert.Empty(Gateway.Writes);
        var suspended = State.Load(Config).Deployments["a"];
        Assert.NotNull(suspended.Review);
        Assert.Null(suspended.Presence);
        await Manager.ResetHistory("a", suspended, row, default);
        Assert.Equal(SyncStatus.Excluded, Bind("a").Status);
        await Manager.SetSync(Bind("a"), true, default);
        Assert.Empty(State.Load(Config).Deployments);
        Assert.Empty(Gateway.Writes);
        await Act(new(ActionKind.Rename, "a"));
    }

    [Fact]
    public async Task BlockRequiresVerifiedReadBack()
    {
        await Start();
        await Sync();
        Gateway.Models.RemoveAt(0);
        await Sync();
        Gateway.IgnorePatch = true;
        var failure = await Sync();
        Assert.False(failure.Success);
        var state = State.Load(Config);
        Assert.False(state.Deployments["a"].AutoBlocked);
        Assert.Single(state.Pending);
        Assert.False((await Sync()).Success);
        Assert.Single(Gateway.Writes);
    }

    [Fact]
    public async Task DryRunCreatesNoFilesAndNeverAcquiresMutationLock()
    {
        await Start();
        using var locked = await Disk.Acquire(Config.Data, default);
        var before = File.ReadAllBytes(Config.StateFile);
        Assert.True((await Sync(true)).Success);
        Assert.Equal(before, File.ReadAllBytes(Config.StateFile));
        await Assert.ThrowsAsync<ConfigurationError>(() => Disk.Acquire(Config.Data, default, 30));
    }
}
