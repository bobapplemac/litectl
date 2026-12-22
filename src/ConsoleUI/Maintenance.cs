using System.Text.Json;

namespace Litectl.ConsoleUI;

internal sealed partial class Tui
{
    private sealed record UpdateCheck(int Version, DateTimeOffset Checked, string? Latest);

    public string? InstallRevision { get; private set; }
    private UpdateCheck? update;
    private string? updateError;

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
                new("auto", automatic ? "Turn off automatic checks" : "Enable daily update checks",
                    () => Change("updates.check_automatically", !automatic))
            };
            if (update?.Latest is { } latest && Releases.Number(latest) > Releases.Number(Program.Revision))
            {
                choices.Add(new("install", "Install " + latest, () => nav.Confirm($"Update to {latest}?",
                    ["Close the console, verify the signed release and replace the executable.",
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
            return new($"litectl {Program.Revision}", choices,
                ["GitHub   bobapplemac/litectl", automatic ? "Daily checks on · manual installation" : "Automatic checks off",
                 updateError ?? (update == null ? "Not checked" : $"Checked {update.Checked:u} · {update.Latest ?? "no stable release"}")]);
        });
    }

    private void Diagnostics()
    {
        if (offline) throw new ConfigurationError("Go online to test gateway access.");
        var manager = new Manager(settings, api);
        Run("Checking the installation and read access", manager.Doctor, report =>
            nav.Message(report.Summary, report.Results.Select(x => $"{x.Target}   {x.Result}").ToArray()));
    }

    private void Identities()
    {
        nav.Push(() => new("Saved identities", state.Decisions.OrderBy(p => p.Key).Select(entry =>
        {
            string key = entry.Key;
            var decision = entry.Value;
            var offer = offers.FirstOrDefault(o => o.Key == key);
            string label = offer?.Suggested != null ? "review" : decision.Name.Provisional ? "provisional" : "accepted";
            return new Choice(key, $"{decision.Name.Title}   {key}   {label}", () =>
            {
                var registered = state.Deployments.Where(p => Registry.Key(p.Value.Provider, p.Value.Route) == key).ToArray();
                List<Choice> choices = registered.Select(pair => new Choice(pair.Key, "Preview name migration · " + pair.Key,
                    () => Preview(new(ActionKind.Rename, pair.Key)))).ToList();
                if (offer != null) choices.Add(new("offer", "View current offering", () => Detail(key)));
                if (registered.Length == 0) choices.Add(new("forget", "Forget saved identity", () =>
                    nav.Confirm("Forget this identity?", ["This changes local naming suggestions only."], "Forget", () =>
                        Run("Checking saved identities", async token =>
                        {
                            using var file = await Disk.Acquire(settings.Data, token);
                            settings.CheckCurrent();
                            var data = State.Load(settings);
                            if (data.Deployments.Values.Any(m => Registry.Key(m.Provider, m.Route) == key) ||
                                data.Decisions.GetValueOrDefault(key) != decision) throw new ConfigurationError("Identity changed. Refresh first.");
                            data.Decisions.Remove(key);
                            data.Save(settings);
                            return data;
                        }, next => { nav.Back(); state = next; Rebuild(); }))));
                nav.Push(() => new(key, choices,
                    [$"Saved   {decision.Name.Id} · {decision.Name.Title}",
                     $"Proposed at acceptance   {decision.Candidate.Id} · {decision.Candidate.Title}",
                     offer?.Suggested is { } latest ? $"Current suggestion   {latest.Id} · {latest.Title}" : offer?.Evidence ?? "Catalog unavailable"]));
            }, decision.Name.Id);
        }), state.Decisions.Count == 0 ? ["Add a model or confirm its canonical name to remember its identity."] : null), results: true);
    }
}
