using System.Text.Json;

namespace Litectl.ConsoleUI;

internal sealed partial class Tui
{
    private sealed record UpdateCheck(int Version, DateTimeOffset Checked, string? Latest);

    public string? InstallRevision { get; private set; }
    private UpdateCheck? update;
    private string? updateError;
    private string? AvailableUpdate => update?.Latest is { } tag && Releases.Number(tag) > Releases.Number(Program.Revision) ? tag : null;

    private void CheckAutomatically()
    {
        updateError = null;
        update = null;
        if (!settings.Get<bool>("updates.check_automatically")) return;
        var path = Path.Combine(settings.Cache, "updates.json");
        try
        {
            if (File.Exists(path)) update = JsonSerializer.Deserialize<UpdateCheck>(File.ReadAllText(path), Disk.Json);
            if (update is { Version: 1 } && update.Checked <= DateTimeOffset.UtcNow
                && update.Checked.AddDays(1) > DateTimeOffset.UtcNow) return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        Background(CheckRelease, result => update = result, e => updateError = Problems.Describe(e));
    }

    private async Task<UpdateCheck> CheckRelease(CancellationToken token)
    {
        if (offline) throw new ConfigurationError("Go online to check for updates.");
        string file = Path.Combine(settings.Cache, "updates.json");
        var target = await new Releases(client, Program.Revision).Find(null, token);
        var result = new UpdateCheck(1, DateTimeOffset.UtcNow, target);
        token.ThrowIfCancellationRequested();
        try { Disk.Write(file, JsonSerializer.Serialize(result, Disk.Json)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return result;
    }

    private void UpdateMenu()
    {
        nav.Push(() =>
        {
            var automatic = settings.Get<bool>("updates.check_automatically");
            var choices = new List<Choice>
            {
                new("check", "Check GitHub now", () => Run("Checking releases", CheckRelease, result =>
                {
                    updateError = null;
                    update = result;
                    nav.Notice = result.Latest == null ? "No stable release available" : $"Latest stable   {result.Latest}";
                })),
                new("auto", "Automatic checks   " + OnOff(automatic),
                    () => Change("updates.check_automatically", !automatic))
            };
            if (update?.Latest is { } latest && Releases.Number(latest) > Releases.Number(Program.Revision))
            {
                choices.Insert(0, new("notes", "Read release notes · " + latest, () => Run("Reading release notes",
                    ct => new Releases(client, Program.Revision).Notes(latest, ct),
                    text => nav.Message("Release notes · " + latest, text.Split('\n')))));
                choices.Insert(0, new("install", "Install " + latest, () => nav.Confirm($"Update to {latest}?",
                    ["Close the console, verify the release checksums and replace the executable.",
                     "Installation may request elevation. Your settings and data stay in place."], "Exit and update", () =>
                    {
                        if (offline) throw new ConfigurationError("Go online to install an update.");
                        InstallRevision = latest;
                        nav.Exit();
                    })));
            }
            choices.Add(new("licenses", "License and third-party notices", () =>
            {
                List<string> lines = [];
                foreach (var resource in new[] { "Litectl.License", "Litectl.Notice", "Litectl.RuntimeNotice" })
                {
                    using var stream = typeof(Tui).Assembly.GetManifestResourceStream(resource)!;
                    using var reader = new StreamReader(stream);
                    lines.AddRange(reader.ReadToEnd().Split('\n'));
                }
                nav.Message("License and notices", [.. lines]);
            }));
            return new("About and updates", choices,
                [$"litectl {Program.Revision} · bobapplemac/litectl",
                 updateError ?? (update == null ? "Not checked" : $"Checked {Age(update.Checked)} · {update.Latest ?? "no stable release"}")]);
        });
    }

    private void Diagnostics()
    {
        if (offline) throw new ConfigurationError("Go online to test gateway access.");
        var manager = new Manager(settings, api, ReportProgress);
        Run("Checking the installation and read access", manager.Doctor, report =>
            nav.Message(report.Summary, report.Results.Select(x => $"{x.Target}   {x.Result}").ToArray()));
    }
}
