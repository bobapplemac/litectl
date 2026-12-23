using Litectl.ConsoleUI;

namespace Litectl.Tests;

public class OverviewTests : ManagerTests
{
    [Fact]
    public async Task FullSuccessSurvivesSelectionAndFailedAttempt()
    {
        Gateway.Add("a");
        await Manager.Sync(true, null, default);
        Assert.Empty(SyncHistory.Read(Config).Runs);
        await Manager.Sync(false, null, default, scheduled: true);
        var first = SyncHistory.Read(Config);
        Assert.True(Assert.Single(first.Runs).Scheduled);
        Assert.NotNull(first.LastSuccess);
        Assert.Equal(first.LastSuccess, first.LastScheduled);
        await Manager.Sync(false, new HashSet<string> { "a" }, default);
        Gateway.DenyCatalog = true;
        await Manager.Sync(false, null, default);
        var result = SyncHistory.Read(Config);
        Assert.Equal(3, result.Runs.Length);
        Assert.False(result.Runs[1].Full);
        Assert.Equal(1, result.Runs[0].Failed);
        Assert.Equal(first.LastSuccess, result.LastSuccess);
        for (int i = 0; i < 42; i++) result = result.Append(result.Runs[0]);
        Assert.Equal(30, result.Runs.Length);
    }

    [Fact]
    public void ClockHonorsLocalDaysAndGracePeriod()
    {
        var now = new DateTimeOffset(2026, 12, 22, 3, 14, 0, TimeSpan.Zero);
        var daily = CronWindow.Calculate("0 3 * * *", now, TimeZoneInfo.Utc);
        var previous = now.AddDays(-1).AddMinutes(-14);
        Assert.Equal(previous, daily.Due);
        Assert.Equal(previous.AddDays(2), daily.Next);
        var history = new SyncHistory([], now, previous);
        Assert.False(daily.Overdue(history, false));
        var late = CronWindow.Calculate("0 3 * * *", now.AddMinutes(2), TimeZoneInfo.Utc);
        Assert.True(late.Overdue(history, false));
        Assert.False(late.Overdue(history with { ScheduleSince = now }, false));
        Assert.False(late.Overdue(history, true));
        Assert.Equal(6, CronWindow.Calculate("0 */6 * * *", now, TimeZoneInfo.Utc).Next!.Value.Hour);
        Assert.Equal(DayOfWeek.Sunday, CronWindow.Calculate("0 3 * * 7", now, TimeZoneInfo.Utc).Next!.Value.DayOfWeek);
        Assert.Null(CronWindow.Calculate("0 0 31 2 *", now, TimeZoneInfo.Utc).Next);
    }

    [Fact]
    public void DeletionWarningsUseTypedActionAndClipboardEncodesPlainText()
    {
        var row = new Outcome("id", "provider", true, "Localized", Alias: "alias") { Action = SyncAction.Remove };
        Assert.Contains(Tui.SyncLines([row], true), line => line.Contains("Cannot be undone"));
        Assert.DoesNotContain(Tui.SyncLines([row with { Action = SyncAction.Unchanged, Result = "remove permanently" }]), line => line.Contains("Permanent removals"));
        Assert.Equal("\x1b]52;c;YWJj\x07", Tui.ClipboardSequence("abc"));
    }
}
