namespace Litectl.ConsoleUI;

internal sealed partial class Tui
{
    private SyncHistory history = new([]);
    private string cronStatus = "Checking";
    private bool legacyCron;
    private CronWindow? window;
    private long windowMinute = -1;

    private CronWindow Window()
    {
        var minute = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60;
        if (window == null || windowMinute != minute)
        {
            windowMinute = minute;
            window = CronWindow.Calculate(settings.Schedule, DateTimeOffset.UtcNow, TimeZoneInfo.Local);
        }
        return window;
    }

    private void ScheduleStatus(string current)
    {
        string binary = Environment.ProcessPath!;
        cronStatus = Cron.Status(settings, binary, current);
        legacyCron = cronStatus == "Installed" && !current.Contains(Cron.Command(settings, binary), StringComparison.Ordinal);
        window = null;
    }

    private bool Overdue => cronStatus == "Installed" && (!legacyCron || history.Runs.Any(r => r.Full))
        && Window().Overdue(history, legacyCron);
    private bool ScheduleIssue => Overdue || cronStatus is "Missing" or "Differs from settings" ||
        cronStatus == "Unavailable" && settings.Get<bool>("schedule.enabled");

    private View Models()
    {
        var last = history.Runs.FirstOrDefault(r => r.Full);
        var lines = new List<string>
        {
            online ? $"{deployments.Length} models · {deployments.Count(b => b.Included)} included in sync · {deployments.Select(b => b.Provider?.Id).OfType<string>().Distinct().Count()} providers"
                : gatewayError ?? (offline ? "Offline" : "Connecting to LiteLLM"),
            last != null ? $"Last full sync   {Age(last.End)} · {last.Summary}" :
                history.LastSuccess != null ? $"Last successful full sync   {Age(history.LastSuccess)}" :
                history.Runs.Length == 0 && state.LastSync != null ? $"Last sync   {Age(state.LastSync)} · scope unknown" :
                "Last full sync   none recorded"
        };
        if (settings.Configured)
            lines.Add(cronStatus == "Installed" ? "Next sync        " + Window().NextLabel : "Automatic sync   " + cronStatus);
        var issues = Issues();
        if (issues.Count > 0) lines.Add("! " + (issues.Count == 1 ? issues[0].Label : $"{issues.Count} issues need attention"));
        return new("Models", [
            .. settings.Configured && !offline ? new[] { new Choice("sync", "Sync all models", () => PreviewSync(null)) } : [],
            new("all", "View models", () => ListDeployments("All models", _ => true)),
            new("refresh", "Refresh", () => Reload(start: true)),
            .. issues.Count > 0 ? new[] { new Choice("issues", "Review issues", () => nav.Push(() => new("Review issues", Issues())), Warning: true) } : [],
            .. history.Runs.Length > 0 ? new[] { new Choice("history", "Sync history", HistoryMenu) } : []
        ], lines);
    }

    private List<Choice> Issues()
    {
        List<Choice> issues = [];
        if (PendingCount > 0) issues.Add(new("pending", $"Review pending actions   {PendingCount}", PendingActions));
        if (ScheduleIssue) issues.Add(new("cron", Overdue ? "Scheduled sync overdue · check schedule" : "Check cron job · " + cronStatus, Schedule));
        var failed = history.Runs.FirstOrDefault();
        if (failed == null || !failed.Interrupted && failed.Failed == 0) failed = history.Runs.FirstOrDefault(r => r.Full);
        if (failed != null && (failed.Failed > 0 || failed.Interrupted))
            issues.Add(new("failed", $"Incomplete sync · {failed.Scope} · review results", () => ShowRun(failed)));
        if (online)
            foreach (var binding in deployments.Where(b => b.Included && b.Row.Blocked == true && b.History?.AutoBlocked == true))
                issues.Add(new(binding.Row.Id, $"{DeploymentItem.BlockReason(binding)}   {binding.Row.Alias}", () => Inspect(binding.Row.Id)));
        return issues;
    }

    private void HistoryMenu() => nav.Push(() => new("Sync history",
        history.Runs.Select((r, index) => new Choice(index.ToString(),
            $"{r.End.LocalDateTime:MMM dd HH:mm}  {Frame.Cell(r.Scope, 17)}  {(r.Scheduled ? "Cron" : "Other"),-6} {r.Changed,6} {(r.Interrupted ? "Stopped" : r.Failed.ToString()),7}",
            () => ShowRun(r), Warning: r.Failed > 0 || r.Interrupted)),
        Header: "  Local time    Scope              Source  Changed  Failed"), results: true);

    private void ShowRun(SyncRun run) => nav.Message(run.Scope,
        [$"{run.End.LocalDateTime:yyyy-MM-dd HH:mm:ss} · {TimeZoneInfo.Local.Id} · {(run.Scheduled ? "Scheduled" : "Interactive or CLI")} · {run.Seconds:0.0}s",
         run.Summary, "", .. run.Details]);
}
