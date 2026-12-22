namespace Litectl.Tests;

public class ConnectionTests : ManagerTests
{
    private const string Id = "openrouter";
    private const string Other = "team/beta key";

    [Theory]
    [InlineData("openference", "OpenAI_Compatible", "custom_openai")]
    [InlineData("openuncensored", "OpenAI_Compatible", "custom_openai")]
    [InlineData("openrouter", "Openrouter", "openrouter")]
    [InlineData("aimlapi", "AIML", "aiml")]
    public async Task CredentialLabelIsIndependentOfRoutingAndRotation(string id, string label, string adapter)
    {
        Assert.Equal(adapter, ProviderFiles.BuiltIns()[id].Definition.LiteLlm.Adapter);
        var create = await Manager.Connection(id, Other, ConnectionAction.Create, default);
        await Manager.Connect(create, "synthetic-key", default);
        Assert.Equal(label, Gateway.LastCredentialInfo!["custom_llm_provider"]!.GetValue<string>());
        var rotate = await Manager.Connection(id, Other, ConnectionAction.Replace, default);
        await Manager.Connect(rotate, "synthetic-replacement", default);
        Assert.Empty(Gateway.LastCredentialInfo!);
    }

    [Fact]
    public async Task CreateAssociateDisconnectAndExplicitReconnect()
    {
        var original = Gateway.Add("old");
        await Act(new(ActionKind.Rename, "old"));
        var plan = await Manager.Connection(Id, Other, ConnectionAction.Create, default);
        Assert.True(Assert.Single(await Manager.Connect(plan, "synthetic-provider-value", default)).Success);
        Assert.DoesNotContain("synthetic-provider-value", File.ReadAllText(Config.StateFile));
        var link = State.Load(Config).Associations[Id];
        Assert.Equal(Other, link.Primary);
        Assert.Contains(Id, link.Alternatives);
        Assert.Equal(original.Credential, Gateway.Get("old").Credential);
        var add = await Act(new(ActionKind.Add, FakeGateway.Unrelated, Id));
        Assert.Equal(Other, Gateway.Get(add.Id).Credential);
        var disconnect = await Manager.Connection(Id, Other, ConnectionAction.Pause, default);
        Assert.Equal(2, disconnect.Affected.Length);
        Gateway.Calls.Clear();
        Assert.All(await Manager.Connect(disconnect, null, default), item => Assert.True(item.Success));
        Assert.Equal(2, Gateway.Writes.Count);
        Assert.True(Gateway.Get("old").Blocked);
        Assert.True(Gateway.Get(add.Id).Blocked);
        Assert.Equal(SyncStatus.Paused, Bind("old").Status);
        Assert.Empty(await Manager.Sync(false, null, default));
        Assert.True(State.Load(Config).Associations[Id].Disconnected);
        Assert.Contains(Other, Gateway.Credentials);
        await Api.Discover([Id, Other], default);
        Assert.True(State.Load(Config).Associations[Id].Disconnected);
        var reconnect = await Manager.Connection(Id, Other, ConnectionAction.Resume, default);
        await Manager.Connect(reconnect, null, default);
        Assert.False(State.Load(Config).Associations[Id].Disconnected);
        Assert.True(Bind("old").Included);
        Assert.Equal(4, Gateway.Writes.Count);
        Assert.False(Gateway.Get("old").Blocked);
        Assert.False(Gateway.Get(add.Id).Blocked);
    }

    [Fact]
    public async Task SharedDependenciesAreRecheckedBeforeRotation()
    {
        Gateway.Add("outside");
        var plan = await Manager.Connection(Id, Id, ConnectionAction.Replace, default);
        Assert.Single(plan.Affected);
        Assert.Contains("in use", plan.DeletionGate);
        Gateway.Add("other");
        await Assert.ThrowsAsync<ConfigurationError>(() => Manager.Connect(plan, "new-value", default));
        Assert.Empty(Gateway.Writes);
        var next = await Manager.Connection(Id, Id, ConnectionAction.Replace, default);
        var result = Assert.Single(await Manager.Connect(next, "new-value", default));
        Assert.Contains("untested", result.Result);
        Assert.Equal("PATCH /credentials/openrouter", Assert.Single(Gateway.Writes));
        Assert.DoesNotContain("new-value", File.ReadAllText(Config.StateFile));
    }

    [Fact]
    public async Task IncompleteDisconnectDoesNotMarkDisconnected()
    {
        Gateway.Add("a");
        await Act(new(ActionKind.Rename, "a"));
        Gateway.Add("b", "b", FakeGateway.Unrelated);
        await Act(new(ActionKind.Rename, "b"));
        Gateway.Rows.Remove("a");
        Gateway.Calls.Clear();
        await Assert.ThrowsAsync<ConfigurationError>(() => Manager.Connection(Id, Id, ConnectionAction.Pause, default));
        Assert.Empty(Gateway.Writes);
        var state = State.Load(Config);
        Assert.Equal(2, state.Deployments.Count);
        Assert.True(Bind("b").Included);
        Assert.Empty(state.Associations);
    }

    [Fact]
    public async Task PermissionDenialIsNeverAnInvitationToReplace()
    {
        Gateway.DenyLookup = true;
        await Assert.ThrowsAsync<ConfigurationError>(() => Manager.Connection(Id, Id, ConnectionAction.Create, default));
        await Assert.ThrowsAsync<ConfigurationError>(() => Manager.Connection(Id, Id, ConnectionAction.Replace, default));
        Assert.Empty(Gateway.Writes);
        Gateway.DenyLookup = false;
        var check = await Manager.Connection(Id, Id, ConnectionAction.Inspect, default);
        Assert.Contains("cannot prove", check.DeletionGate);
        await Assert.ThrowsAsync<ConfigurationError>(() => Manager.Connect(check, null, default));
        Assert.Empty(Gateway.Writes);
    }
}
