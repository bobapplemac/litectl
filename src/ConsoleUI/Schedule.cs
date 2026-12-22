namespace Litectl.ConsoleUI;

internal sealed partial class Tui
{
    private void ScheduleChoices(string current, Action<string> preview, bool manual = false)
    {
        void Time(int? day)
        {
            nav.Ask("Local time (HH:mm)", Cron.StartTime(current), time => preview(Cron.At(time, day)),
                false, "Use 24-hour time, for example 03:00.");
        }

        nav.Push(() => new("Change schedule",
            [
                new("hour", "Hourly", () => preview("0 * * * *")),
                new("six", "Every 6 hours", () => preview("0 */6 * * *")),
                new("twelve", "Every 12 hours", () => preview("0 */12 * * *")),
                new("day", "Daily", () => Time(null)),
                new("week", "Weekly", () => nav.Push(() => new("Day of week",
                    Enumerable.Range(1, 7).Select(i => new Choice(i.ToString(), ((DayOfWeek)(i % 7)).ToString(), () => Time(i % 7)))))),
                new("custom", "Custom cron expression", () => nav.Ask("Five numeric cron fields", current, preview,
                    false, "Minute, hour, day of month, month, day of week."))
            ], ["Local time · hourly intervals start at midnight.", manual ? "Preview only · no changes to cron." : "Saving enables automatic sync."]));
    }
}
