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
             "Use a dedicated management key. Discovery leaves models alone."]));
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

    private void Setup(bool returnToOffering, bool keyOnly = false)
    {
        void Connect(string url)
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
                    if (keyOnly)
                    {
                        Reload(start: true);
                        nav.Notice = "Management key saved · gateway access verified";
                        return;
                    }
                    if (!returnToOffering) ResetPages();
                    Reload(start: true);
                    nav.Push(() => new("Connected to LiteLLM",
                        [
                            .. returnToOffering ? new[] { new Choice("return", "Return to selected offering", nav.Back) } : [],
                            new("review", "Review models and sync", () => { nav.Back(); nav.Go(ModelsTab); nav.Root(); }),
                            new("cron", "Set up automatic sync", Schedule),
                            new("browse", "Browse catalog", () => { nav.Back(); nav.Go(CatalogTab); nav.Root(); })
                        ],
                        [$"{count} models visible · supported providers sync by default",
                         "Review exclusions in Models before enabling cron.",
                         "Cron is optional. You can set it up later in Settings."]));
                }, e => ConnectionFailed(Problems.Describe(e), returnToOffering));
            }, true, "Send only to " + proposed.Gateway,
                "Use a dedicated key or ${VARIABLE}. Input is masked.",
                "Enter tests read access and saves private settings on success.");
        }
        if (keyOnly) Connect(settings.Gateway);
        else nav.Ask("LiteLLM gateway URL", settings.Gateway, Connect, false,
            "Use HTTPS or a trusted private HTTP address.", "Changing the gateway requires entering its own key.");
    }

    private void ResetPages()
    {
        for (int tab = 3; tab >= 0; tab--)
        {
            nav.Go(tab);
            nav.Root();
        }
    }

    private static string OnOff(bool enabled) => enabled ? "On" : "Off";

    private static string Age(DateTimeOffset? timestamp)
    {
        if (timestamp == null) return "never";
        var age = DateTimeOffset.UtcNow - timestamp.Value;
        return age.TotalMinutes < 1 ? "just now" : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min ago"
            : age.TotalDays < 1 ? $"{(int)age.TotalHours} h ago" : $"{(int)age.TotalDays} d ago";
    }

    private string GatewayStatus() => offline ? "Offline" : online ? "Connected" : gatewayError != null ? "Needs attention" : "Checking";

    private View Preferences() => new("Settings",
        [
            new("connection", "LiteLLM connection", GatewayMenu),
            new("sync", "Synchronization", Policy),
            new("identity", "Naming", Naming),
            new("color", "Appearance", Appearance),
            new("maintenance", "Maintenance", Maintenance),
            new("updates", AvailableUpdate is { } tag ? $"About and updates   {tag} available" : "About and updates", UpdateMenu)
        ], [settings.Configured ? $"{settings.Gateway} · {GatewayStatus()}" : "No gateway configured"]);

    private void GatewayMenu() => nav.Push(() =>
    {
        List<Choice> choices = [];
        if (settings.Configured && !offline)
            choices.Add(new("test", "Test connection", () => Run("Checking LiteLLM read access",
                ct => api.Inventory(ct), rows => { Reload(); nav.Notice = $"Connected · {rows.Count} visible models"; })));
        choices.Add(new("setup", settings.Configured ? "Change gateway" : "Connect to LiteLLM", Setup));
        if (settings.Configured)
            choices.Add(new("key", "Update management key", () => Setup(false, keyOnly: true)));
        choices.Add(new("offline", offline ? "Go online" : "Work offline", () =>
        {
            if (!offline) Offline();
            else { offline = false; Reload(start: true); }
        }));
        return new("LiteLLM connection", choices, [settings.Configured ? $"{settings.Gateway} · {GatewayStatus()}" : "No gateway configured"]);
    });

    private void Appearance()
    {
        nav.Push(() => new("Appearance", new[] { "cyan", "blue", "green", "yellow", "magenta", "white" }
            .Select(color => new Choice(color, color + (color == settings.Accent ? "   current" : ""),
                () => Change("appearance.accent", color))), ["Accent color · move to preview, Enter to save, Esc to cancel."]));
        nav.Page.Selection = settings.Accent;
        nav.Page.PreviewColor = true;
    }

    private void Maintenance() => nav.Push(() => new("Maintenance",
        [
            .. offline || !settings.Configured ? Array.Empty<Choice>() : [new("doctor", "Run diagnostics", Diagnostics)],
            .. offline ? Array.Empty<Choice>() : [new("refresh", "Refresh all catalogs", () => Refresh("*"))],
            new("cache", "Catalog cache", CacheMenu),
            new("files", "Files and directories", () => nav.Message("Files and directories",
                $"Executable      {Environment.ProcessPath}", $"Configuration   {settings.FilePath}",
                $"State           {settings.StateFile}", $"Cache           {settings.Cache}",
                $"Providers       {settings.Providers}", $"Logs            {Path.Combine(settings.DirectoryPath, "logs")}"))
        ], offline ? ["Offline · go online under LiteLLM connection for network checks."] : null));

    private void Policy() => nav.Push(() => new("Synchronization",
        [
            new("schedule", $"Automatic sync           {(cronStatus == "Installed" ? Cron.Describe(settings.Schedule) : settings.Configured ? cronStatus : "Off")}", Schedule),
            new("enable", $"Auto-disable and recover models   {OnOff(settings.AutoDisable)}",
                () => Change("sync.auto_disable_missing_models", !settings.AutoDisable)),
            new("threshold", $"Missing confirmations    {settings.Threshold}",
                () => Number("sync.missing_model_confirmations", "Confirmations (1–100)")),
            new("retired", $"Remove explicitly retired models   {OnOff(settings.AutoRemoveRetired)}", () =>
            {
                const string key = "sync.auto_remove_retired_models";
                if (settings.AutoRemoveRetired) Change(key, false);
                else nav.Confirm("Enable permanent removal?",
                    ["Manual and scheduled sync will delete included models after an explicit retirement date.",
                     "This cannot be undone. Existing clients can lose access.",
                     "Missing listings and expired free offers never trigger removal. Credentials stay in LiteLLM."],
                    "Enable automatic removal", () => Change(key, true));
            }),
            new("temperature", $"Expose temperature   {OnOff(settings.ExposeTemperature)}",
                () => Change("sync.expose_temperature", !settings.ExposeTemperature)),
            new("providers", "Provider policies", () => nav.Message("Provider policies",
                ["Sync can restore models after a catalog return or backend recovery. Expired models stay disabled.",
                 .. files.Providers.Values.Select(v =>
                {
                    var p = v.Definition;
                    var mode = !p.Enabled || !p.Sync.Enabled || state.For(p).Disconnected ? "paused"
                        : !(p.Sync.AutoDisableMissingModels ?? settings.AutoDisable) ? "off"
                        : !p.Catalog.TracksAbsences ? "missing listings warn only"
                        : $"absence threshold {p.Sync.MissingModelConfirmations ?? settings.Threshold}"
                          + (p.Diagnostics?.EndpointPricing == "openuncensored" ? " · backend checks" : "");
                    return $"{p.DisplayName}   {mode}";
                })]))
        ], ["Open Automatic sync to review timing and cron status."]));

    private void Number(string key, string label) => nav.Ask(label, settings.Get<int>(key).ToString(), input =>
    {
        if (!int.TryParse(input, out int number)) throw new ConfigurationError("Enter a whole number.");
        Change(key, number);
    });

    private void CacheMenu() => nav.Push(() => new("Catalog cache",
        [
            new("interval", $"Refresh interval   {settings.CacheLifetime.TotalHours} hours",
                () => Number("cache.refresh_interval_hours", "Hours between refreshes (1–8760)"))
        ],
        ["models.dev   " + names.Label(settings), .. catalogs.Select(p => $"{p.Key}   {p.Value.Label(settings)}"),
            "Sync always fetches a fresh catalog."]));

    private void Refresh(string id)
    {
        if (offline) throw new ConfigurationError("Go online under Settings > LiteLLM connection to refresh.");
        Reload(refresh: id);
    }

    private void Change(string key, object value)
    {
        var original = settings;
        var next = settings.With(key, value);
        Run("Saving settings", async ct => { await Save(original, next, ct); return next; },
            updated =>
            {
                settings = updated;
                Reload();
                if (key is "appearance.accent" or "sync.provider_suffix") nav.Back();
                nav.Notice = "Settings saved";
            });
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
            ScheduleStatus(current);
            string status = cronStatus;
            var owner = nav.Page;
            var original = settings;
            var choices = new List<Choice>();
            if (legacyCron)
                choices.Add(new("identify", "Identify future scheduled runs", () => PreviewCron(original.Schedule, true)));
            if (status != "Installed")
                choices.Add(new("install", $"Enable {Cron.Describe(original.Schedule)}", () => PreviewCron(original.Schedule, true)));
            choices.Add(new("custom", "Change schedule", () => ScheduleChoices(original.Schedule, s => PreviewCron(s, true))));
            if (status != "Off")
                choices.Add(new("remove", "Disable automatic sync", () => PreviewCron(original.Schedule, false)));
            choices.Add(new("details", "Technical details", () => nav.Message("Technical details",
                Cron.Command(original, binary), "Account   " + Environment.UserName + " · local time")));
            nav.Push(() => new("Automatic sync", choices,
                [$"Cron job   {status}", $"Timezone   {TimeZoneInfo.Local.Id}",
                 status == "Installed" ? "Next run   " + Window().NextLabel : "No verified next run",
                 "Last successful full sync   " + Age(history.LastSuccess),
                 .. Overdue ? new[] { "No successful sync recorded for the expected run." } : Array.Empty<string>(),
                 .. legacyCron ? new[] { "Legacy cron job · resave the schedule to identify scheduled runs." } : Array.Empty<string>(),
                 "Saved schedule   " + Cron.Describe(original.Schedule)]));

            void PreviewCron(string schedule, bool install)
            {
                var previous = original;
                var proposed = previous.With("schedule.cron", schedule).With("schedule.enabled", install);
                nav.Confirm(install ? "Install cron job?" : "Remove cron job?",
                    [$"Account   {Environment.UserName} · local time",
                     install ? Cron.Describe(proposed.Schedule) : "Remove only this configuration’s scheduled job.",
                     Cron.Command(proposed, binary),
                     "Provision any required environment variables separately for cron."],
                    install ? "Install job" : "Remove job", () => Run("Writing and verifying crontab", async token =>
                    {
                        using var file = await Disk.Acquire(previous.Data, token);
                        previous.CheckCurrent();
                        await Cron.Install(proposed, binary, current, token);
                        proposed.Save();
                        (SyncHistory.Read(proposed) with { ScheduleSince = install ? DateTimeOffset.UtcNow : null }).Save(proposed);
                        return proposed;
                    }, updated => { settings = updated; Reload(); nav.PopTo(owner); nav.Notice = install ? "Schedule installed and verified" : "Automatic sync disabled"; }));
            }
        }, e =>
        {
            void Manual(string schedule) => nav.Message("Manual cron job",
                "No changes made. Check for an existing job before installing manually.",
                $"Account   {Environment.UserName} · local time · {Cron.Describe(schedule)}",
                Cron.Command(settings.With("schedule.cron", schedule), binary),
                "Provision required environment variables separately for cron.");
            nav.Push(() => new("Automatic sync",
                [
                    new("preview", "Preview schedule", () => ScheduleChoices(settings.Schedule, Manual, manual: true)),
                    new("show", "Show saved cron command", () => Manual(settings.Schedule))
                ], ["Cron status unavailable · " + Problems.Describe(e),
                    "Preview only. No job will be installed or changed."]));
        });
    }
}
