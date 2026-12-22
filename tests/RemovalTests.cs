namespace Litectl.Tests;

public class RemovalTests : ManagerTests
{
    [Fact]
    public async Task UnknownProviderNeedsNeitherCatalogNorCredentialAccess()
    {
        Gateway.Add("external", "Shared", credential: "other");
        Gateway.Params("external")["api_base"] = "https://unmapped.example/v1";
        Gateway.Params("external")["model"] = "unsupported/private";
        Gateway.Credentials.Add("other");
        var sibling = Gateway.Add("sibling", "Shared");
        Gateway.DenyLookup = Gateway.DenyCatalog = true;
        Assert.Equal(SyncStatus.Unsupported, Bind("external").Status);
        var plan = await Act(new(ActionKind.Remove, "external"));
        Assert.Null(plan.History);
        Assert.Equal("sibling", Assert.Single(plan.Siblings).Id);
        Assert.False(Gateway.Rows.ContainsKey("external"));
        Assert.True(Changes.Same(sibling, Gateway.Get("sibling")));
        Assert.Contains("other", Gateway.Credentials);
        Assert.Equal("POST /model/delete", Assert.Single(Gateway.Writes));
        Assert.DoesNotContain(Gateway.Calls, c => c.Contains("/api/v1/models"));
        Assert.Empty(State.Load(Config).Pending);
    }

    [Fact]
    public async Task DirectRemovalWorksWhenExcludedOrDisconnected()
    {
        Gateway.Add("excluded");
        Gateway.Add("paused", "another");
        await Manager.SetSync(Bind("excluded"), false, default);
        await Act(new(ActionKind.Remove, "excluded"));
        Assert.Empty(State.Load(Config).Exclusions);
        var plan = await Manager.Connection("openrouter", "openrouter", ConnectionAction.Disconnect, default);
        await Manager.Connect(plan, null, default);
        Assert.Equal(SyncStatus.Paused, Bind("paused").Status);
        await Act(new(ActionKind.Remove, "paused"));
        Assert.Empty(Gateway.Rows);
        Assert.Equal(2, Gateway.Writes.Count);
        Assert.Contains("openrouter", Gateway.Credentials);
    }

    [Fact]
    public async Task TeamPublicAliasSiblingsAreProtectedAndConfigRowsAreReadOnly()
    {
        foreach (string id in new[] { "a", "b" })
        {
            Gateway.Add(id, "internal-" + id);
            Gateway.Info(id)["team_id"] = "one";
            Gateway.Info(id)["team_public_model_name"] = "Shared";
        }
        Gateway.Add("config");
        Gateway.Info("config")["db_model"] = false;
        Assert.False(Gateway.Get("config").CanRemove);
        Assert.Null(Assert.Single(await Manager.Preview([new(ActionKind.Remove, "config")], default)).Plan);
        Assert.False(Gateway.Get("a").CanWrite);
        var plan = await Preview(new(ActionKind.Remove, "a"));
        Assert.Equal("b", Assert.Single(plan.Siblings).Id);
        Gateway.Info("b")["blocked"] = true;
        Assert.False(Assert.Single(await Manager.Commit([plan], default)).Success);
        Assert.Empty(Gateway.Writes);
        await Act(new(ActionKind.Remove, "a"));
        Assert.True(Gateway.Get("b").Blocked);
        Assert.Equal("POST /model/delete", Assert.Single(Gateway.Writes));
    }

    [Fact]
    public async Task NoDeletionAfterTargetOrGroupChangesOrInBatches()
    {
        Gateway.Add("a");
        var plan = await Preview(new(ActionKind.Remove, "a"));
        Gateway.Add("b");
        Assert.False(Assert.Single(await Manager.Commit([plan], default)).Success);
        var one = await Preview(new(ActionKind.Remove, "a"));
        var two = await Preview(new(ActionKind.Remove, "b"));
        await Assert.ThrowsAsync<ConfigurationError>(() => Manager.Commit([one, two], default));
        Gateway.Info("a")["display_name"] = "Edited elsewhere";
        Assert.False(Assert.Single(await Manager.Commit([one], default)).Success);
        Assert.Empty(Gateway.Writes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LostAcknowledgementNeverRetriesOrReenrollsASurvivor(bool reappears)
    {
        Gateway.Add("a");
        var plan = await Preview(new(ActionKind.Remove, "a"));
        Gateway.LoseReply = true;
        Assert.False(Assert.Single(await Manager.Commit([plan], default)).Success);
        var pending = Assert.Single(State.Load(Config).Pending).Value;
        if (reappears) Gateway.Add("a", "reused");
        Assert.False(Assert.Single(await Manager.Sync(false, null, default)).Success);
        await Manager.Recover("a", pending, false, default);
        Assert.Single(State.Load(Config).Pending);
        await Manager.Recover("a", pending, true, default);
        Assert.Empty(State.Load(Config).Pending);
        Assert.Empty(await Manager.Sync(false, null, default));
        Assert.Equal(reappears, State.Load(Config).Exclusions.ContainsKey("a"));
        Assert.Equal("POST /model/delete", Assert.Single(Gateway.Writes));
    }
}
