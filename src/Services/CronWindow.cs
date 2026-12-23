namespace Litectl;

// Estimate numeric five-field cron in host local time. The host scheduler owns DST policy.
internal sealed record CronWindow(DateTimeOffset? Due, DateTimeOffset? Next, string Zone)
{
    public static CronWindow Calculate(string expression, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!Cron.Valid(expression)) throw new ConfigurationError("Invalid cron schedule.");
        var f = expression.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        static SortedSet<int> Values(string field, int min, int max)
        {
            SortedSet<int> set = [];
            foreach (string part in field.Split(','))
            {
                var pair = part.Split('/');
                int step = pair.Length == 2 ? int.Parse(pair[1]) : 1;
                string[] range = pair[0].Split('-');
                int first = pair[0] == "*" ? min : int.Parse(range[0]);
                int last = pair[0] == "*" ? max : int.Parse(range[^1]);
                for (long i = first; i <= last; i += step) set.Add((int)i);
            }
            return set;
        }
        var minutes = Values(f[0], 0, 59);
        var hours = Values(f[1], 0, 23);
        var days = Values(f[2], 1, 31);
        var months = Values(f[3], 1, 12);
        var weekdays = Values(f[4], 0, 7);
        if (weekdays.Contains(7)) weekdays.Add(0);
        DateTimeOffset? Find(DateTimeOffset instant, int direction)
        {
            var date = TimeZoneInfo.ConvertTime(instant, zone).Date;
            for (int i = 0; i < 366 * 8; i++, date = date.AddDays(direction))
            {
                if (!months.Contains(date.Month)) continue;
                bool dom = days.Contains(date.Day), dow = weekdays.Contains((int)date.DayOfWeek);
                if (!(f[2].StartsWith('*') || f[4].StartsWith('*') ? dom && dow : dom || dow)) continue;
                foreach (var hour in direction > 0 ? hours.AsEnumerable() : hours.Reverse())
                foreach (var minute in direction > 0 ? minutes.AsEnumerable() : minutes.Reverse())
                {
                    var local = date.AddHours(hour).AddMinutes(minute);
                    if (zone.IsInvalidTime(local)) continue;
                    var time = new DateTimeOffset(local, zone.GetUtcOffset(local));
                    if (direction > 0 ? time > instant : time <= instant) return time;
                }
            }
            return null;
        }
        return new(Find(now.AddMinutes(-15), -1), Find(now, 1), zone.Id);
    }

    public string NextLabel => Next == null ? "No matching date" : $"{Next:ddd MMM d HH:mm} · {Zone}";
    public bool Overdue(SyncHistory history, bool legacy)
    {
        var last = legacy ? history.LastSuccess : history.LastScheduled;
        return Due is { } due && (history.ScheduleSince ?? last ?? DateTimeOffset.MinValue) < due
            && (last == null || last < due);
    }
}
