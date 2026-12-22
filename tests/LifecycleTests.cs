using System.Text.Json;

namespace Litectl.Tests;

public abstract class ManagerTests : Temporary, IAsyncLifetime
{
    private protected readonly FakeGateway Gateway = new();
    private protected readonly Manager Manager;
    private protected readonly ModelApi Api;
    private readonly HttpClient client;

    protected ManagerTests()
    {
        Config.Save();
        client = ModelApi.OpenClient(Gateway);
        Api = new(client, Config, _ => null);
        Manager = new(Config, Api);
    }

    public async Task InitializeAsync()
    {
        Assert.NotNull((await new BrowseCache(Config, Api).RefreshNames(default)).Data);
        Gateway.Calls.Clear();
    }

    public Task DisposeAsync()
    {
        client.Dispose();
        Gateway.Dispose();
        return Task.CompletedTask;
    }

    private protected Binding Bind(string id) =>
        new Routes(ProviderFiles.Load(Config.Providers), State.Load(Config)).Bind(Gateway.Get(id));

    private protected async Task<Plan> Preview(Intent request)
    {
        var p = Assert.Single(await Manager.Preview([request], default));
        Assert.True(p.Plan != null, p.Problem);
        return p.Plan!;
    }

    private protected async Task<Plan> Act(Intent request)
    {
        var plan = await Preview(request);
        var result = Assert.Single(await Manager.Commit([plan], default));
        Assert.True(result.Success, result.Result);
        return plan;
    }
}

public class LifecycleTests : ManagerTests
{
    [Fact]
    public async Task CreateOnceAndCheckEquivalentRoutes()
    {
        var intent = new Intent(ActionKind.Add, FakeGateway.Route, "openrouter");
        var first = await Preview(intent);
        Assert.Empty(Gateway.Writes);
        Assert.Equal("openrouter/" + FakeGateway.Route, first.Alias);
        Assert.True(Assert.Single(await Manager.Commit([first], default)).Success);
        Assert.Equal(first.Id, Assert.Single(State.Load(Config).Deployments).Key);
        Assert.Equal(first.Id, Assert.Single(await Manager.Preview([intent], default)).ExistingId);
        Assert.Equal("POST /model/new", Assert.Single(Gateway.Writes));
        var floor = await Act(intent with { Target = intent.Target + ":floor" });
        Assert.EndsWith(":floor", Gateway.Get(floor.Id).Model);
        Assert.EndsWith(":floor", floor.Alias);
        Assert.Equal("display_name", Assert.Single(floor.Changes.Delta).Field);
        Assert.False(Gateway.Info(floor.Id).ContainsKey("max_input_tokens"));
        Assert.DoesNotContain("synthetic-management", File.ReadAllText(Config.StateFile));
    }

    [Fact]
    public async Task RenameStandardizesAndExcludeLeavesGatewayUntouched()
    {
        Gateway.Add("a");
        await Act(new(ActionKind.Rename, "a"));
        var row = Gateway.Get("a");
        Assert.Equal("openrouter/" + FakeGateway.Route, row.Alias);
        Assert.Equal("DeepSeek V4.1 Flash 1017 · OpenRouter", Deployment.Text(row.Info, "display_name"));
        Assert.False(Deployment.Boolean(row.Info, "supports_vision"));
        Assert.Equal("keep", Deployment.Text(row.Info, "custom"));
        Assert.Equal("openrouter", row.Credential);
        Gateway.DenyCatalog = true;
        Gateway.Calls.Clear();
        await Manager.SetSync(Bind("a"), false, default);
        Assert.Equal(SyncStatus.Excluded, Bind("a").Status);
        Assert.True(Changes.Same(row, Gateway.Get("a")));
        Assert.Empty(Gateway.Writes);
        Assert.Empty(State.Load(Config).Deployments);
        Assert.DoesNotContain(Gateway.Calls, c => c.Contains("/api/v1/models"));
    }

    [Fact]
    public async Task StalePreviewCannotOverwriteAnotherEdit()
    {
        Gateway.Add("a");
        var preview = await Preview(new(ActionKind.Rename, "a"));
        Gateway.Info("a")["max_input_tokens"] = 42;
        var result = await Manager.Commit([preview], default);
        Assert.False(Assert.Single(result).Success);
        Assert.Empty(State.Load(Config).Deployments);
        Assert.Empty(Gateway.Writes);
        var fresh = await Preview(new(ActionKind.Rename, "a"));
        Gateway.Models[0]!["context_length"] = 4096;
        Assert.False(Assert.Single(await Manager.Commit([fresh], default)).Success);
        Assert.Empty(Gateway.Writes);
    }

    [Fact]
    public async Task RecheckSpecificTargetImmediatelyBeforeMutation()
    {
        Gateway.Add("a");
        var plan = await Preview(new(ActionKind.Rename, "a"));
        Gateway.Before = request =>
        {
            if (request.RequestUri!.Query.Contains("litellm_model_id")) Gateway.Params("a")["model"] = "different";
        };
        Assert.False(Assert.Single(await Manager.Commit([plan], default)).Success);
        Assert.Empty(Gateway.Writes);
    }

    [Fact]
    public async Task LostCreateAckNeedsReviewAndCannotCreateTwice()
    {
        var request = new Intent(ActionKind.Add, FakeGateway.Route, "openrouter");
        Gateway.LoseReply = true;
        var preview = await Preview(request);
        var result = Assert.Single(await Manager.Commit([preview], default));
        Assert.False(result.Success);
        Assert.DoesNotContain("secret-error", result.Result);
        var state = State.Load(Config);
        Assert.Empty(state.Deployments);
        var pending = Assert.Single(state.Pending);
        Assert.Null(Assert.Single(await Manager.Preview([request], default)).Plan);
        Assert.Single(Gateway.Writes);
        await Manager.Recover(pending.Key, pending.Value, false, default);
        Assert.Empty(State.Load(Config).Pending);
        Assert.Single(State.Load(Config).Deployments);
        Assert.Single(Gateway.Writes);
    }

    [Fact]
    public async Task PartialRenameStaysPendingAndClearingExcludesTheSurvivor()
    {
        Gateway.Add("a");
        var preview = await Preview(new(ActionKind.Rename, "a"));
        Gateway.IgnorePatch = true;
        Assert.False(Assert.Single(await Manager.Commit([preview], default)).Success);
        var state = State.Load(Config);
        Assert.Empty(state.Deployments);
        Assert.Single(state.Pending);
        await Assert.ThrowsAsync<ConfigurationError>(() => Manager.Recover("a", state.Pending["a"], false, default));
        await Manager.Recover("a", state.Pending["a"], true, default);
        Assert.Equal(SyncStatus.Excluded, Bind("a").Status);
        Assert.Empty(State.Load(Config).Pending);
        Assert.Empty(State.Load(Config).Deployments);
    }

    [Fact]
    public async Task CollisionAcrossSelectionIsolatedFromValidRows()
    {
        Gateway.Add("a", "A");
        Gateway.Add("b", "B");
        Gateway.Add("c", "C", FakeGateway.Unrelated);
        var result = await Manager.Preview(new[] { "a", "b", "c" }.Select(x => new Intent(ActionKind.Rename, x)), default);
        Assert.All(result.Take(2), r => Assert.Contains("collision", r.Problem));
        Assert.NotNull(result[2].Plan);
        Assert.Empty(Gateway.Writes);
        await Manager.Commit([result[2].Plan!], default);
        Assert.Equal("c", Assert.Single(State.Load(Config).Deployments).Key);
        Assert.Equal("B", Gateway.Get("b").Alias);
    }

    [Fact]
    public async Task BlockUnblockAndRemoveOneWithSibling()
    {
        Gateway.Add("a");
        await Act(new(ActionKind.Rename, "a"));
        var sibling = Gateway.Add("b", Gateway.Get("a").Alias);
        await Act(new(ActionKind.Disable, "a"));
        Assert.True(Gateway.Get("a").Blocked);
        await Act(new(ActionKind.Enable, "a"));
        Assert.False(Gateway.Get("a").Blocked);
        Assert.Null(State.Load(Config).Deployments["a"].Presence);
        var removal = await Act(new(ActionKind.Remove, "a"));
        Assert.Equal("b", Assert.Single(removal.Siblings).Id);
        Assert.Empty(State.Load(Config).Deployments);
        Assert.True(Changes.Same(sibling, Gateway.Get("b")));
        Assert.Contains("openrouter", Gateway.Credentials);
        Assert.Equal("POST /model/delete", Gateway.Writes.Last());
    }
}
