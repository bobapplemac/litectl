namespace Litectl.ConsoleUI;

internal sealed partial class Tui
{
    private void Welcome()
    {
        nav.Push(() => new("Welcome to litectl",
            [
                new("setup", "Connect to LiteLLM", Setup),
                new("browse", "Browse public catalogs", nav.Back),
                new("offline", "Work offline", () => { nav.Back(); Offline(); })
            ],
            ["Find one model, compare providers and choose the exact route.",
             "Use a dedicated management key. Discovery leaves deployments alone."]));
    }

    private void Offline()
    {
        offline = true;
        Reload();
        nav.Notice = "Offline · cached catalogs only";
    }

    private void ConnectionFailed(string reason, bool returnToOffering = false)
    {
        if (nav.Input != null || nav.QuitPrompt || busy != null) { nav.Notice = reason; return; }
        nav.Push(() => new("Connection failed",
            [
                new("edit", "Correct connection", () => { nav.Back(); Setup(returnToOffering); }),
                .. settings.Configured ? new[] { new Choice("retry", "Retry saved connection", () => { nav.Back(); Reload(start: true); }) } : [],
                new("offline", "Work offline", () => { nav.Back(); Offline(); })
            ], [reason, "Your saved settings have not changed."]));
    }

    private void Setup() => Setup(returnToOffering: false);

    private void Setup(bool returnToOffering)
    {
        nav.Ask("LiteLLM gateway URL", settings.Gateway, url =>
        {
            var proposed = settings.With("litellm.base_url", url.Trim());
            nav.Ask("Dedicated management key", "", value =>
            {
                if (string.IsNullOrWhiteSpace(value)) throw new ConfigurationError("A dedicated key is required.");
                var next = proposed.With("litellm.management_key", value);
                var original = settings;
                Run("Checking LiteLLM read access", async token =>
                {
                    var probe = new ModelApi(client, next, Environment.GetEnvironmentVariable);
                    var rows = await probe.Inventory(token);
                    await Save(original, next, token);
                    return rows.Count;
                }, count =>
                {
                    settings = next;
                    offline = false;
                    if (!returnToOffering) ResetPages();
                    Reload(start: true);
                    nav.Push(() => new("Connected to LiteLLM",
                        [
                            .. returnToOffering ? new[] { new Choice("return", "Return to selected offering", nav.Back) } : [],
                            new("review", "Review deployments and sync", () => { nav.Back(); nav.Go(DeploymentsTab); nav.Root(); }),
                            new("cron", "Set up daily sync", Schedule),
                            new("browse", "Browse models", () => { nav.Back(); nav.Go(ModelsTab); nav.Root(); })
                        ],
                        [$"{count} deployments visible · supported providers sync by default",
                         "Review exclusions in Deployments before enabling cron.",
                         "Cron is optional. You can set it up later in Settings."]));
                }, e => ConnectionFailed(Problems.Describe(e), returnToOffering));
            }, true, "Send only to " + proposed.Gateway,
                "Use a dedicated key or ${VARIABLE}. Input is masked.",
                "Enter tests read access and saves private settings on success.");
        }, false, "Use HTTPS or a trusted private HTTP address.", "Changing the gateway requires entering its own key.");
    }

    private void ResetPages()
    {
        for (int tab = 3; tab >= 0; tab--)
        {
            nav.Go(tab);
            nav.Root();
        }
    }

    private View Preferences() => new($"Settings   ·   litectl {Program.Revision}",
        [
            new("connection", settings.Configured ? "Change gateway or key" : "Connect to LiteLLM", Setup),
            new("offline", offline ? "Go online" : "Work offline", () =>
            {
                if (!offline) Offline();
                else { offline = false; Reload(start: true); }
            }),
            new("schedule", "Schedule and cron status", Schedule),
            new("sync", "Sync and display names", Policy),
            new("cache", "Catalog cache", CacheMenu),
            new("color", "Appearance", () => nav.Push(() => new("Accent color",
                new[] { "cyan", "blue", "magenta", "green", "yellow", "white" }.Select(color =>
                    new Choice(color, color + (color == settings.Accent ? "   current" : ""), () => Change("appearance.accent", color)))))),
            new("identity", "Naming", Naming),
            new("doctor", "Read-only diagnostics", Diagnostics),
            new("updates", "Updates and revision", UpdateMenu)
        ], [settings.Configured ? settings.Gateway : "No gateway configured", settings.FilePath]);

    private void Policy()
    {
        nav.Push(() => new("Sync settings",
            [
                new("suffix", "Provider suffix   " + (settings.ProviderSuffix == "always" ? "Every model" : "Duplicate titles only"),
                    () => nav.Push(() => new("Provider suffix",
                    [
                        new("always", "Every model (default)", () => Change("sync.provider_suffix", "always")),
                        new("duplicates", "Duplicate titles only", () => Change("sync.provider_suffix", "duplicates"))
                    ], ["Example   Ergo 1.0 · OpenRouter", "Applies to shared LiteLLM display names on the next sync.",
                        "Current   " + (settings.ProviderSuffix == "always" ? "Every model" : "Duplicate titles only")]))),
                new("enable", settings.AutoDisable ? "Turn automatic disabling off" : "Turn automatic disabling on",
                    () => Change("sync.auto_disable_missing_models", !settings.AutoDisable)),
                new("threshold", $"Confirmations   {settings.Threshold}", () => Number("sync.missing_model_confirmations", "Confirmations (2–100)"))
            ],
            ["Only verified complete, fresh catalogs qualify. Manual enable resets history.",
                .. files.Providers.Values.Select(v =>
                {
                    var p = v.Definition;
                    var mode = !p.Enabled || !p.Sync.Enabled || !(p.Sync.AutoDisableMissingModels ?? settings.AutoDisable)
                        ? "off" : p.Catalog.Completeness == null ? "warning only" : $"requires {p.Sync.MissingModelConfirmations ?? settings.Threshold} complete absences";
                    return $"{p.DisplayName}   {mode}";
                })]));
    }

    private void Number(string key, string label) => nav.Ask(label, settings.Get<int>(key).ToString(), input =>
    {
        if (!int.TryParse(input, out int number)) throw new ConfigurationError("Enter a whole number.");
        Change(key, number);
    });

    private void CacheMenu() => nav.Push(() => new("Catalog cache",
        [
            new("refresh", "Refresh catalogs", () => Refresh("*")),
            new("interval", $"Refresh interval   {settings.CacheLifetime.TotalHours} hours",
                () => Number("cache.refresh_interval_hours", "Hours between refreshes (1–8760)"))
        ],
        ["models.dev   " + names.Label(settings), .. catalogs.Select(p => $"{p.Key}   {p.Value.Label(settings)}"),
            "Sync always fetches a fresh catalog."]));

    private void Refresh(string id)
    {
        if (offline) throw new ConfigurationError("Go online in Settings to refresh.");
        Reload(refresh: id);
    }

    private void Change(string key, object value)
    {
        var original = settings;
        var next = settings.With(key, value);
        Run("Saving settings", async ct => { await Save(original, next, ct); return next; },
            updated => { settings = updated; Reload(); nav.Notice = "Settings saved"; });
    }

    private static async Task Save(Settings previous, Settings next, CancellationToken token)
    {
        using var file = await Disk.Acquire(previous.Data, token);
        previous.CheckCurrent();
        if (previous.AutoDisable && !next.AutoDisable)
        {
            var state = State.Load(previous);
            foreach (var (id, history) in state.Deployments.ToArray())
                state.Deployments[id] = history with { Presence = null };
            state.Save(previous);
        }
        next.Save();
    }

    private void Schedule()
    {
        if (!settings.Configured) throw new ConfigurationError("Connect to LiteLLM before scheduling sync.");
        string binary = Environment.ProcessPath!;
        if (Path.GetFileName(binary) == "dotnet") throw new ConfigurationError("Use the published executable to schedule sync.");
        Run("Reading this account's crontab", Cron.Read, current =>
        {
            string status = Cron.Status(settings, binary, current);
            nav.Push(() => new("Cron   ·   " + status,
                [
                    new("install", "Install or replace job", () => PreviewCron(settings.Schedule, true)),
                    new("custom", "Change schedule", () => nav.Ask("Five numeric cron fields", settings.Schedule, s => PreviewCron(s, true))),
                    new("remove", "Remove this job", () => PreviewCron(settings.Schedule, false))
                ], [Cron.Command(settings, binary), "Account " + Environment.UserName + " · local time"]));

            void PreviewCron(string schedule, bool install)
            {
                var previous = settings;
                var proposed = previous.With("schedule.cron", schedule).With("schedule.enabled", install);
                nav.Confirm(install ? "Install cron job?" : "Remove cron job?",
                    [$"Account   {Environment.UserName} · local time", Cron.Command(proposed, binary),
                     "Provision any required environment variables separately for cron."],
                    install ? "Install job" : "Remove job", () => Run("Writing and verifying crontab", async token =>
                    {
                        using var file = await Disk.Acquire(previous.Data, token);
                        previous.CheckCurrent();
                        await Cron.Install(proposed, binary, current, token);
                        proposed.Save();
                        return proposed;
                    }, updated => { settings = updated; nav.Back(); Schedule(); }));
            }
        }, e => nav.Message("Cron unavailable", Problems.Describe(e), "Manual job for " + Environment.UserName,
            Cron.Command(settings, binary), "Provision required environment variables separately for cron."));
    }
}
