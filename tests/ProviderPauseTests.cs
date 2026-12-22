using System.Net;

namespace Litectl.Tests;

public class ProviderPauseTests : ManagerTests
{
    private Task<ConnectionPlan> PreviewPause(bool resume = false) =>
        Manager.Connection("openrouter", "openrouter", resume ? ConnectionAction.Resume : ConnectionAction.Pause, default);

    private void AddOtherProvider()
    {
        Gateway.Add("other", "Shared", "other-model", "openference");
        Gateway.Params("other")["api_base"] = "https://api.openference.com/v1";
        Gateway.Params("other")["model"] = "other-model";
        Gateway.Params("other")["custom_llm_provider"] = "custom_openai";
        Assert.Equal("openference", Bind("other").Provider!.Id);
    }

    [Fact]
    public async Task PauseIncludesExcludedModelsAndResumeOnlyRestoresOwnedBlocks()
    {
        Gateway.Add("one", "Shared");
        Gateway.Add("two", "Shared");
        Gateway.Add("disabled", "Already blocked");
        Gateway.Info("disabled")["blocked"] = true;
        AddOtherProvider();
        await Manager.SetSync(Bind("two"), false, default);
        var preview = await PreviewPause();
        Assert.Equal(2, preview.Steps.Count(s => s.Change));
        Assert.Empty(Gateway.Writes);
        Assert.All(await Manager.Connect(preview, null, default), r => Assert.True(r.Success, r.Result));
        Assert.True(Gateway.Get("one").Blocked);
        Assert.True(Gateway.Get("two").Blocked);
        Assert.False(Gateway.Get("other").Blocked);
        Assert.Equal(2, State.Load(Config).ProviderBlocks.Count);
        Assert.Equal(SyncStatus.Paused, Bind("one").Status);
        Assert.Null((await Manager.Preview([new(ActionKind.Add, FakeGateway.Unrelated, "openrouter")], default)).Single().Plan);
        var resumed = new Manager(Config, Api);
        var resume = await PreviewPause(true);
        Assert.All(await resumed.Connect(resume, null, default), r => Assert.True(r.Success, r.Result));
        Assert.Equal(4, Gateway.Writes.Count);
        Assert.False(Gateway.Get("one").Blocked);
        Assert.False(Gateway.Get("two").Blocked);
        Assert.True(Gateway.Get("disabled").Blocked);
        Assert.Equal(SyncStatus.Excluded, Bind("two").Status);
        Assert.Empty(State.Load(Config).ProviderBlocks);
    }

    [Fact]
    public async Task RejectStaleMembershipBeforePausing()
    {
        Gateway.Add("a");
        var plan = await PreviewPause();
        Gateway.Add("b");
        await Assert.ThrowsAsync<ConfigurationError>(() => Manager.Connect(plan, null, default));
        Assert.Empty(Gateway.Writes);
        Assert.True(Bind("a").Included);
    }

    [Fact]
    public async Task InterruptedPauseCanBeVerifiedAndResumedWithoutRepeatingWrites()
    {
        Gateway.Add("a");
        Gateway.LoseReply = true;
        var failed = await Manager.Connect(await PreviewPause(), null, default);
        Assert.Contains(failed, r => !r.Success);
        var state = State.Load(Config);
        Assert.Equal(ActionKind.PauseModel, state.Pending["a"].Action);
        Assert.Empty(state.ProviderBlocks);
        Gateway.LoseReply = false;
        await Manager.Recover("a", state.Pending["a"], false, default);
        Assert.Single(Gateway.Writes);
        Assert.Single(State.Load(Config).ProviderBlocks);
        await Manager.Connect(await PreviewPause(true), null, default);
        Assert.False(Gateway.Get("a").Blocked);
    }

    [Fact]
    public async Task PartialPauseStaysPausedAndRetryOnlyTouchesRemainingModels()
    {
        Gateway.Add("a", "One");
        Gateway.Add("b", "Two");
        Gateway.Instead = request => request.Method == HttpMethod.Patch && request.RequestUri!.AbsolutePath == "/model/b/update"
            ? FakeGateway.Json(new {}, HttpStatusCode.Forbidden) : null;
        var failed = await Manager.Connect(await PreviewPause(), null, default);
        Assert.Contains(failed, r => !r.Success);
        Assert.Equal(SyncStatus.Paused, Bind("b").Status);
        Assert.True(Gateway.Get("a").Blocked);
        Gateway.Instead = null;
        Gateway.Calls.Clear();
        var retry = await PreviewPause();
        Assert.Equal("b", Assert.Single(retry.Steps, s => s.Change).Id);
        await Manager.Connect(retry, null, default);
        Assert.Equal("PATCH /model/b/update", Assert.Single(Gateway.Writes));
        Assert.True(Gateway.Get("b").Blocked);
    }

    [Fact]
    public async Task ChangedRouteIsNeverReenabled()
    {
        Gateway.Add("a");
        await Manager.Connect(await PreviewPause(), null, default);
        var resume = await PreviewPause(true);
        Gateway.Params("a")["model"] = "openrouter/" + FakeGateway.Unrelated;
        await Assert.ThrowsAsync<ConfigurationError>(() => Manager.Connect(resume, null, default));
        Assert.True(Gateway.Get("a").Blocked);
        Assert.Single(Gateway.Writes);
    }

    [Fact]
    public async Task NewResumePreviewSkipsVanishedRowsAndKeepsNewBlocks()
    {
        Gateway.Add("old", "Old");
        Gateway.Add("keep", "Keep");
        await Manager.Connect(await PreviewPause(), null, default);
        Gateway.Rows.Remove("old");
        Gateway.Add("new", "New");
        Gateway.Info("new")["blocked"] = true;
        var plan = await PreviewPause(true);
        Assert.Contains(plan.Steps, s => s.Id == "old" && !s.Change && s.Description.Contains("Skip"));
        Assert.Equal("keep", Assert.Single(plan.Steps, s => s.Change).Id);
        await Manager.Connect(plan, null, default);
        Assert.False(Gateway.Get("keep").Blocked);
        Assert.True(Gateway.Get("new").Blocked);
        Assert.Empty(State.Load(Config).ProviderBlocks);
    }

    [Fact]
    public async Task ProviderSyncUsesLiveMembershipAndPreservesOtherProvidersAndExclusions()
    {
        Gateway.Add("a", "Shared");
        Gateway.Add("excluded", "Two");
        await Manager.SetSync(Bind("excluded"), false, default);
        AddOtherProvider();
        var preview = await Manager.Sync(true, null, default, providerId: "openrouter");
        Assert.Equal("a", Assert.Single(preview).Target);
        Assert.Empty(Gateway.Writes);
        var results = await Manager.Sync(false, new HashSet<string> { "a" }, default, preview, "openrouter");
        Assert.True(Assert.Single(results).Success);
        Assert.Equal("PATCH /model/a/update", Assert.Single(Gateway.Writes));
        Assert.DoesNotContain(Gateway.Calls, c => c.Contains("openference.com"));
        Assert.Equal("a", Assert.Single(State.Load(Config).Deployments).Key);
    }
}

public class ScheduleTests
{
    [Theory]
    [InlineData("0 * * * *", "Hourly")]
    [InlineData("0 */6 * * *", "Every 6 hours")]
    [InlineData("0 */12 * * *", "Every 12 hours")]
    [InlineData("5 3 * * *", "Daily at 03:05")]
    [InlineData("59 23 * * 0", "Sunday at 23:59")]
    [InlineData("15 8 * * 1-5", "Custom · 15 8 * * 1-5")]
    public void DisplaySchedules(string schedule, string expected)
    {
        Assert.True(Cron.Valid(schedule));
        Assert.Equal(expected, Cron.Describe(schedule));
    }

    [Fact]
    public void RequireValidLocalTimeAndDay()
    {
        Assert.Equal("0 0 * * *", Cron.At("00:00", null));
        Assert.Equal("3 14 * * 1", Cron.At("14:03", 1));
        Assert.Throws<ConfigurationError>(() => Cron.At("24:00", null));
        Assert.Throws<ConfigurationError>(() => Cron.At("11:60", null));
        Assert.Throws<ConfigurationError>(() => Cron.At("03:30", 7));
    }
}
