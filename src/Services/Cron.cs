using System.Diagnostics;
using System.Globalization;

namespace Litectl;

internal static class Cron
{
    public static string At(string time, int? day)
    {
        if (!TimeOnly.TryParseExact(time.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            || day is < 0 or > 6) throw new ConfigurationError("Use a valid time from 00:00 to 23:59.");
        return $"{start.Minute} {start.Hour} * * {day?.ToString(CultureInfo.InvariantCulture) ?? "*"}";
    }

    public static string StartTime(string expression)
    {
        var fields = expression.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return fields.Length == 5 && Number(fields[0], out int minute) && Number(fields[1], out int hour)
            ? $"{hour:00}:{minute:00}" : "03:00";
    }

    public static string Describe(string expression)
    {
        var fields = expression.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields is ["0", "*", "*", "*", "*"]) return "Hourly";
        if (fields is ["0", "*/6" or "*/12", "*", "*", "*"]) return $"Every {fields[1][2..]} hours";
        if (fields is [_, _, "*", "*", var day] && Number(fields[0], out _) && Number(fields[1], out _))
        {
            if (day == "*") return "Daily at " + StartTime(expression);
            if (Number(day, out int n)) return $"{(DayOfWeek)(n % 7)} at {StartTime(expression)}";
        }
        return "Custom · " + expression;
    }

    public static bool Valid(string expression)
    {
        var fields = expression.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 5 || expression.Length > 128) return false;
        int[] mins = [0, 0, 1, 1, 0], maxes = [59, 23, 31, 12, 7];
        for (int i = 0; i < fields.Length; i++)
        {
            foreach (string part in fields[i].Split(','))
            {
                var step = part.Split('/');
                if (step.Length > 2 || step.Length == 2 && (!Number(step[1], out int by) || by < 1 || by > maxes[i] + 1))
                    return false;
                if (step[0] == "*") continue;
                var range = step[0].Split('-');
                if (range.Length > 2 || !Number(range[0], out var a) || !Number(range[^1], out var b)
                    || a < mins[i] || b > maxes[i] || a > b || step.Length == 2 && range.Length != 2) return false;
            }
        }
        return true;
    }

    private static bool Number(string text, out int n) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out n);
    private static string Quote(string text)
    {
        if (!Path.IsPathFullyQualified(text) || text.Contains('%') || text.Any(char.IsControl))
            throw new ConfigurationError("Cron needs absolute paths without percent signs or control characters.");
        return "'" + text.Replace("'", "'\\''") + "'";
    }

    private static string Marker(Settings config, string binary) => " # litectl-" + Disk.Hash(binary + "\n" + config.FilePath);
    public static string Command(Settings config, string binary) =>
        $"{config.Schedule} LITECTL_SCHEDULED=1 {Quote(binary)} sync --config {Quote(config.FilePath)}";

    public static string Edit(string previous, Settings config, string binary)
    {
        var marker = Marker(config, binary);
        var lines = previous.Split('\n').Where(line => !line.EndsWith(marker, StringComparison.Ordinal));
        var content = string.Join('\n', lines);
        if (config.Get<bool>("schedule.enabled"))
            content += (content.Length > 0 && !content.EndsWith('\n') ? "\n" : "") + Command(config, binary) + marker + "\n";
        return content;
    }

    public static string Status(Settings config, string binary, string current)
    {
        var jobs = current.Split('\n').Where(line => line.EndsWith(Marker(config, binary), StringComparison.Ordinal)).ToArray();
        if (jobs.Length == 0) return config.Get<bool>("schedule.enabled") ? "Missing" : "Off";
        return jobs.Length == 1 && config.Get<bool>("schedule.enabled") && (jobs[0] == Command(config, binary) + Marker(config, binary)
            || jobs[0] == Command(config, binary).Replace(" LITECTL_SCHEDULED=1 ", " ") + Marker(config, binary))
            ? "Installed" : "Differs from settings";
    }

    public static async Task<string> Read(CancellationToken token) => await Invoke(null, token);

    public static async Task Install(Settings config, string binary, string previewed, CancellationToken token)
    {
        var current = await Read(token);
        if (current != previewed) throw new ConfigurationError("Crontab changed. Review it again.");
        var next = Edit(current, config, binary);
        if (next != current) await Invoke(next, token);
        if (await Read(token) != next) throw new ConfigurationError("Crontab read-back differed. Check crontab -l.");
    }

    private static async Task<string> Invoke(string? input, CancellationToken token)
    {
        const string path = "/usr/bin/crontab";
        if (!File.Exists(path)) throw new ConfigurationError("No crontab utility. Schedule the displayed command manually.");
        using var p = new Process
        {
            StartInfo = new(path, input == null ? "-l" : "-")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                UseShellExecute = false, Environment = { ["LC_ALL"] = "C" }
            }
        };
        p.Start();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var stdout = p.StandardOutput.ReadToEndAsync(deadline.Token);
            var stderr = p.StandardError.ReadToEndAsync(deadline.Token);
            if (input != null) await p.StandardInput.WriteAsync(input.AsMemory(), deadline.Token);
            p.StandardInput.Close();
            await p.WaitForExitAsync(deadline.Token);
            string output = await stdout, message = await stderr;
            if (p.ExitCode == 0) return output;
            if (input == null && p.ExitCode == 1 && output == "" && message.StartsWith("no crontab for ", StringComparison.Ordinal))
                return "";
            throw new ConfigurationError("Crontab unavailable or refused the change. Check the account and permissions.");
        }
        finally { if (!p.HasExited) p.Kill(); }
    }
}
