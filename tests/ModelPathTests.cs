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
        Assert.Equal("openrouter/" + intent.Target, Gateway.Get(plan.Id).Model);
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
}
