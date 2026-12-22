using Litectl.ConsoleUI;

namespace Litectl.Tests;

public class NamingTests : ManagerTests
{
    [Fact]
    public async Task LabRulesCoverNewRoutesAndVariantsWithoutChangingUpstreamRequests()
    {
        var state = State.Load(Config);
        state.LabMappings.Add("deepseek", "preferred");
        state.Save(Config);
        var plan = await Preview(new(ActionKind.Add, FakeGateway.Route, "openrouter"));
        Assert.Equal("openrouter/preferred/deepseek-v4.1-flash-1017", plan.Alias);
        Assert.Equal(FakeGateway.Route, plan.Offer!.Route);
        Assert.False(plan.Decision!.IsOverride());
        var variant = await Preview(new(ActionKind.Add, FakeGateway.Route + ":floor", "openrouter"));
        Assert.Equal(plan.Alias + ":floor", variant.Alias);
        Assert.EndsWith(":floor", variant.Offer!.Route);
        var other = plan.Offer with { Provider = ProviderFiles.BuiltIns()["openference"].Definition,
            Name = new("deepseek/new-release-uncensored", "New release (Uncensored)") };
        Assert.Equal("openference/preferred/new-release-uncensored", state.Apply(other).Alias);
    }

    [Fact]
    public async Task MappingPreviewRequiresSavedRuleAndApprovalAndPreservesHistory()
    {
        Gateway.Add("a");
        var request = new Intent(ActionKind.Rename, "a");
        var old = await Act(request);
        var before = File.ReadAllBytes(Config.StateFile);
        Gateway.Calls.Clear();
        var rules = new Dictionary<string, string> { ["deepseek"] = "preferred" };
        var projected = Assert.Single(await Manager.Preview([request], default, rules)).Plan!;
        Assert.NotEqual(old.Alias, projected.Alias);
        Assert.Equal(before, File.ReadAllBytes(Config.StateFile));
        Assert.False(Assert.Single(await Manager.Commit([projected], default)).Success);
        Assert.Empty(Gateway.Writes);

        var state = State.Load(Config);
        state.LabMappings.Add("deepseek", "preferred");
        state.Save(Config);
        var sync = Assert.Single(await Manager.Sync(false, null, default));
        Assert.True(sync.Success);
        Assert.DoesNotContain(sync.Notes!, n => n.Contains("Identity changed"));
        Assert.Equal(old.Alias, Gateway.Get("a").Alias);
        var plan = await Preview(request);
        Assert.True(Assert.Single(await Manager.Commit([plan], default)).Success);
        Assert.Equal(projected.Alias, Gateway.Get("a").Alias);
        Assert.Equal(old.Row.Model, Gateway.Get("a").Model);
        state = State.Load(Config);
        Assert.False(Assert.Single(state.Decisions).Value.IsOverride());
        state.LabMappings.Clear();
        state.Save(Config);
        Assert.Equal(old.Alias, (await Preview(request)).Alias);
    }

    [Fact]
    public async Task OverrideSharesOnlyAnExactRegistryIdentity()
    {
        var offer = (await Preview(new(ActionKind.Add, FakeGateway.Route, "openrouter"))).Offer!;
        var state = State.Load(Config);
        var edit = offer.Name with { Title = "Preferred title" };
        state.Decisions[offer.Key] = state.Remember(offer, edit);
        var other = offer with { Provider = ProviderFiles.BuiltIns()["openference"].Definition };
        Assert.Equal(edit.Title, state.Apply(other).Name.Title);
        Assert.Equal(offer.Name.Title, state.Apply(other with { ConfirmIdentity = true }).Name.Title);
        Assert.Equal(offer.Name.Title, state.Apply(other with { Name = offer.Name with { Id = offer.Name.Id + ":floor" } }).Name.Title);
        var changed = offer with { Name = offer.Name with { Title = "Upstream title" } };
        Assert.False(state.Apply(changed).ConfirmIdentity);
        Assert.Equal(edit.Title, state.Apply(changed).Name.Title);
    }

    [Fact]
    public async Task MappingCollisionOffersAnEditWithoutChangingEitherRow()
    {
        Gateway.Add("a", "existing");
        Gateway.Add("b", "openrouter/preferred/deepseek-v4.1-flash-1017", FakeGateway.Unrelated);
        var item = Assert.Single(await Manager.Preview([new(ActionKind.Rename, "a")], default,
            new() { ["deepseek"] = "preferred" }));
        Assert.Null(item.Plan);
        Assert.Equal("preferred/deepseek-v4.1-flash-1017", item.Collision!.Id);
        Assert.Empty(Gateway.Writes);
    }

    [Fact]
    public async Task AnExplicitOriginalLabCanBeKeptForOneRoute()
    {
        Gateway.Add("a");
        var state = State.Load(Config);
        state.LabMappings.Add("deepseek", "preferred");
        state.Save(Config);
        var plan = await Act(new(ActionKind.Rename, "a", Name: new(FakeGateway.Route, "DeepSeek V4.1 Flash 1017")));
        Assert.True(plan.Decision!.KeepLab);
        Assert.Equal(plan.Alias, (await Preview(new(ActionKind.Rename, "a"))).Alias);
        Assert.Equal("openrouter/" + FakeGateway.Route, plan.Alias);
        Assert.Equal("preferred/other", State.Load(Config).MapLab("deepseek/other"));
    }

    [Fact]
    public void RejectCyclesChainsAndInvalidLabNames()
    {
        Assert.False(State.ValidLabs(new() { ["a"] = "b", ["b"] = "a" }));
        Assert.False(State.ValidLabs(new() { ["a"] = "b", ["b"] = "c" }));
        Assert.False(State.ValidLabs(new() { ["a/b"] = "c" }));
        Assert.True(State.ValidLabs(new() { ["zai-org"] = "z-ai", ["zhipuai"] = "z-ai" }));
    }

    [Fact]
    public void CompactSyncKeepsFailuresWarningsAndDisables()
    {
        var lines = Tui.SyncLines([
            new("quiet","p",true,"unchanged · Present",[],[],0),
            new("blocked","p",true,"disable · Missing",[],[],2),
            new("warn","p",true,"unchanged · Present",[],["Review title"],0),
            new("fail","p",false,"No access")]);
        Assert.DoesNotContain(lines, l => l.Contains("quiet"));
        Assert.Contains(lines, l => l.Contains("disable"));
        Assert.Contains("Review title", lines);
        Assert.Contains(lines, l => l.Contains("No access"));
    }
}
