using System.Text.Json;
using Litectl.ConsoleUI;

namespace Litectl.Tests;

public class ModelPathTests : ManagerTests
{
    private Manager ShortPaths()
    {
        var settings = Config.With("naming.include_lab", false);
        settings.Save();
        return new Manager(Settings.Load(Config.FilePath), Api);
    }

    [Theory]
    [InlineData("aimlapi", "aiml")]
    [InlineData("openrouter", "openrouter")]
    [InlineData("openference", "custom_openai")]
    [InlineData("openuncensored", "custom_openai")]
    public async Task BuiltInsKeepExactUpstreamRouteSeparateFromAdapter(string id, string adapter)
    {
        var plan = Assert.Single(await Manager.Preview([new(ActionKind.Add, FakeGateway.Route, "openrouter")], default)).Plan!;
        var provider = ProviderFiles.BuiltIns()[id].Definition;
        var offer = plan.Offer! with { Provider = provider, Route = "Lab/Mixed-Case:floor" };
        var row = Routes.NewRow(offer, id, "test");
        Assert.Equal(offer.Route, row.Model);
        Assert.Equal(adapter, row.Adapter);
        Assert.Equal(id, row.Credential);
        Assert.Equal(provider.LiteLlm.ApiBase, row.ApiBase);
    }

    [Fact]
    public async Task OmitOnlyLabKeepVariantAndCanonicalIdentity()
    {
        Assert.True(Config.IncludeLab);
        var manager = ShortPaths();
        var intent = new Intent(ActionKind.Add, FakeGateway.Route + ":floor", "openrouter");
        var plan = Assert.Single(await manager.Preview([intent], default)).Plan!;
        Assert.Equal("openrouter/deepseek-v4.1-flash-1017:floor", plan.Alias);
        Assert.Equal(FakeGateway.Route + ":floor", plan.Offer!.Name.Id);
        Assert.Equal(intent.Target, plan.Offer.Route);
        Assert.True(Assert.Single(await manager.Commit([plan], default)).Success);
        Assert.Equal(plan.Alias, Gateway.Get(plan.Id).Alias);
        Assert.Equal(intent.Target, Gateway.Get(plan.Id).Model);
        Assert.Equal("openrouter", Gateway.Get(plan.Id).Adapter);
        Assert.Equal(plan.Offer.Name.Id, State.Load(Config).Deployments[plan.Id].Name!.Id);
    }

    [Fact]
    public async Task ExistingPathsChangeOnlyAfterApprovedRename()
    {
        var original = await Act(new(ActionKind.Add, FakeGateway.Route, "openrouter"));
        var manager = ShortPaths();
        Gateway.Calls.Clear();
        Assert.True(Assert.Single(await manager.Sync(false, null, default)).Success);
        Assert.Empty(Gateway.Writes);
        var intent = new Intent(ActionKind.Rename, original.Id);
        var plan = Assert.Single(await manager.Preview([intent], default)).Plan!;
        Assert.Equal(original.Alias, Gateway.Get(original.Id).Alias);
        Assert.Equal("openrouter/deepseek-v4.1-flash-1017", plan.Alias);
        Assert.True(Assert.Single(await manager.Commit([plan], default)).Success);
        Assert.Equal(plan.Alias, Gateway.Get(original.Id).Alias);
        Assert.Equal(original.Row.Model, Gateway.Get(original.Id).Model);
        Assert.Equal(original.Offer!.Name.Title, State.Load(Config).Deployments[plan.Id].Name!.Title);
        Config.Save();
        Assert.Equal(original.Alias, (await Preview(intent)).Alias);
    }

    [Fact]
    public async Task DifferentLabsCannotClaimOneShortPath()
    {
        var manager = ShortPaths();
        Gateway.Add("other", "openrouter/deepseek-v4.1-flash-1017", FakeGateway.Unrelated);
        var item = Assert.Single(await manager.Preview([new(ActionKind.Add, FakeGateway.Route, "openrouter")], default));
        Assert.Null(item.Plan);
        Assert.NotNull(item.Collision);
        Assert.Empty(Gateway.Writes);
    }

    [Fact]
    public void SummaryShowsKnownValuesAndKeepsUnknownDistinct()
    {
        var data = JsonSerializer.SerializeToElement(new
        {
            max_input_tokens = 131072, max_tokens = 8192, supports_vision = false, supports_function_calling = true,
            reasoning_effort_levels = new[] { "low", "high" }, default_reasoning_effort = "high",
            input_cost_per_token = 0, output_cost_per_token = 0.0000025m
        });
        var summary = string.Join("\n", Tui.ModelSummary(field => Deployment.Value(data, field)));
        Assert.Contains("131,072 context · 8,192 max output", summary);
        Assert.Contains("Vision no · Tools yes · Parallel tools ?", summary);
        Assert.Contains("low, high · default high", summary);
        Assert.Contains("$0 input · $2.5 output", summary);
    }

    [Fact]
    public async Task PathSelectionOnlyPatchesAliasAndRoundTripsVariant()
    {
        var a = await Act(new(ActionKind.Add, FakeGateway.Route + ":floor", "openrouter"));
        var b = await Act(new(ActionKind.Add, FakeGateway.Unrelated, "openrouter"));
        Gateway.Info(a.Id)["display_name"] = "My title";
        Gateway.Params(a.Id)["input_cost_per_token"] = 9;
        var prior = Gateway.Get(a.Id);
        var history = State.Load(Config).Deployments[a.Id];
        Gateway.Calls.Clear();
        Gateway.DenyCatalog = true;
        var preview = await Manager.PreviewPaths(false, default);
        Assert.Equal(2, preview.Eligible.Length);
        Assert.Empty(Gateway.Writes);
        Assert.True(Settings.Load(Config.FilePath).IncludeLab);
        var plan = preview.Eligible.Single(p => p.Id == a.Id);
        Assert.Equal("openrouter/deepseek-v4.1-flash-1017:floor", plan.Alias);
        Assert.True(Assert.Single(await Manager.CommitPaths(false, [plan], default)).Success);
        Assert.Equal(["model_name"], Gateway.LastPatchFields);
        Assert.True(Changes.Same(prior with { Alias = plan.Alias }, Gateway.Get(a.Id)));
        Assert.Equal(history, State.Load(Config).Deployments[a.Id]);
        Assert.Equal(b.Alias, Gateway.Get(b.Id).Alias);
        var saved = Settings.Load(Config.FilePath);
        Assert.False(saved.IncludeLab);
        var manager = new Manager(saved, Api);
        var reverse = await manager.PreviewPaths(true, default);
        Assert.Equal(a.Alias, Assert.Single(reverse.Eligible).Alias);
        Assert.True(Assert.Single(await manager.CommitPaths(true, reverse.Eligible, default)).Success);
        Assert.Equal(["model_name"], Gateway.LastPatchFields);
        Assert.True(Changes.Same(prior, Gateway.Get(a.Id)));
        Assert.True(Settings.Load(Config.FilePath).IncludeLab);
    }

    [Fact]
    public async Task StaleBatchAndOccupiedTargetsAreRejectedBeforeSaving()
    {
        var a = await Act(new(ActionKind.Add, FakeGateway.Route, "openrouter"));
        var b = await Act(new(ActionKind.Add, FakeGateway.Unrelated, "openrouter"));
        var preview = await Manager.PreviewPaths(false, default);
        Gateway.Calls.Clear();
        Gateway.Add("other", preview.Eligible.Single(p => p.Id == a.Id).Alias.ToUpperInvariant());
        await Assert.ThrowsAsync<ConfigurationError>(() => Manager.CommitPaths(false, preview.Eligible, default));
        Assert.Empty(Gateway.Writes);
        Assert.True(Settings.Load(Config.FilePath).IncludeLab);
        await Manager.SetSync(Bind(b.Id), false, default);
        var fresh = await Manager.PreviewPaths(false, default);
        Assert.Empty(fresh.Eligible);
        Assert.Single(fresh.Conflicts);
        Assert.Equal(2, fresh.Skipped.Length);
        Gateway.Rows[a.Id]["model_name"] = "custom";
        Assert.Equal(3, (await Manager.PreviewPaths(false, default)).Skipped.Length);
    }

    [Fact]
    public async Task AmbiguousPatchCanBeVerifiedWithoutWritingAgain()
    {
        var a = await Act(new(ActionKind.Add, FakeGateway.Route, "openrouter"));
        var preview = await Manager.PreviewPaths(false, default);
        Gateway.Calls.Clear();
        Gateway.LoseReply = true;
        Assert.False(Assert.Single(await Manager.CommitPaths(false, preview.Eligible, default)).Success);
        Assert.True(Settings.Load(Config.FilePath).IncludeLab);
        var pending = State.Load(Config).Pending[a.Id];
        Assert.Equal(ActionKind.Path, pending.Action);
        await Manager.Recover(a.Id, pending, false, default);
        Assert.Empty(State.Load(Config).Pending);
        Assert.Single(Gateway.Writes);
    }

    [Fact]
    public async Task BothLabsAreSkippedWhenShorteningWouldMergeAliases()
    {
        await Act(new(ActionKind.Add, FakeGateway.Route, "openrouter", new("first/common", "First")));
        await Act(new(ActionKind.Add, FakeGateway.Unrelated, "openrouter", new("second/common", "Second")));
        var preview = await Manager.PreviewPaths(false, default);
        Assert.Empty(preview.Eligible);
        Assert.Equal(2, preview.Conflicts.Length);
    }
}
