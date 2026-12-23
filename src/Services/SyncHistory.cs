using System.Text.Json;
using System.Text.Json.Serialization;

namespace Litectl;

[JsonConverter(typeof(JsonStringEnumConverter<SyncAction>))]
internal enum SyncAction { Unchanged, Update, Disable, Enable, Remove }

internal sealed record SyncRun(DateTimeOffset End, string Scope, bool Full, bool Scheduled, double Seconds,
    int Checked, int Changed, int Failed, string[] Details, bool Interrupted = false)
{
    [JsonIgnore]
    public string Summary => (Interrupted ? "Interrupted · " : "") + $"{Changed} changed · {Checked - Changed - Failed} unchanged · {Failed} failed";
}

internal sealed record SyncHistory(SyncRun[] Runs, DateTimeOffset? LastSuccess = null,
    DateTimeOffset? LastScheduled = null, DateTimeOffset? ScheduleSince = null)
{
    public static string FileFor(Settings settings) => Path.Combine(settings.Data, "history", settings.Scope + ".json");
    public static SyncHistory Read(Settings settings, bool strict = false)
    {
        try
        {
            var data = JsonSerializer.Deserialize<SyncHistory>(File.ReadAllText(FileFor(settings)), Disk.Json);
            if (data?.Valid == true) return data;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new([]); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        if (strict) throw new ConfigurationError("Cannot back up unreadable sync history.");
        return new([]);
    }

    [JsonIgnore]
    public bool Valid => Runs is { Length: <= 30 } && Runs.All(r => r != null && r.Details != null &&
        r.Details.All(d => d != null) && r.Checked >= 0 && r.Failed >= 0 && r.Changed >= 0 && r.Checked >= (long)r.Failed + r.Changed);

    public void Save(Settings settings) => Disk.Write(FileFor(settings), JsonSerializer.Serialize(this, Disk.Json));

    // Optional summaries never change the result of a verified write.
    public static void Record(Settings settings, string scope, bool full, bool scheduled, TimeSpan elapsed,
        List<Outcome> results, bool finished)
    {
        try
        {
            var details = new List<string>();
            var notable = results.Where(r => r.Changed || !r.Success).ToArray();
            foreach (var row in notable.Take(100))
            {
                details.Add($"{row.Alias ?? row.Target} · {(row.Success ? row.Result : "Failed · " + row.Result)}");
                if (row.Action != SyncAction.Remove)
                    details.AddRange(ChangeText.Differences(row.Changes ?? []).Select(line => "  " + line));
            }
            if (notable.Length > 100) details.Add("Showing the first 100 changes or failures.");
            if (!finished) details.Add("Interrupted or unable to complete. Review pending actions before retrying.");
            var run = new SyncRun(DateTimeOffset.UtcNow, scope, full, scheduled, elapsed.TotalSeconds, results.Count,
                results.Count(r => r.Changed), results.Count(r => !r.Success), [.. details], !finished);
            Read(settings).Append(run).Save(settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        { NLog.LogManager.GetLogger("sync").Warn("Could not save sync history."); }
    }

    public SyncHistory Append(SyncRun run) => this with
    {
        Runs = [run, .. Runs.Take(29)],
        LastSuccess = run.Full && !run.Interrupted && run.Failed == 0 ? run.End : LastSuccess,
        LastScheduled = run.Scheduled && run.Full && !run.Interrupted && run.Failed == 0 ? run.End : LastScheduled
    };
}
