using System.Runtime.InteropServices;

namespace Litectl;

internal sealed record Report(string Command, bool Success, string Summary, Outcome[] Results, bool DryRun = false)
{
    public static Report Reconcile(Outcome[] results, bool dry)
    {
        int passed = results.Count(r => r.Success);
        string summary = results.Length == 0 ? "No deployments eligible for sync." :
            $"{(dry ? "Preview" : "Sync")} · {passed} completed, {results.Length - passed} failed";
        return new("sync", passed == results.Length, summary, results, dry);
    }
}

internal sealed partial class Manager
{
    public Report Status()
    {
        if (!settings.Configured) return new("status", true, "Unconfigured. Run litectl in a terminal for setup.", []);
        var state = State.Load(settings);
        var files = ProviderFiles.Load(settings.Providers);
        var cache = new BrowseCache(settings, api);
        var items = new List<Outcome>();
        foreach (var error in files.Errors) items.Add(new("definition", "", false, error));
        items.Add(new("cache", "models.dev", true, cache.Names().Label(settings)));
        foreach (var (id, manifest) in files.Providers)
        {
            var p = manifest.Definition;
            var policy = !p.Enabled || !p.Sync.Enabled ? "suspended"
                : !(p.Sync.AutoDisableMissingModels ?? settings.AutoDisable) ? "off"
                : !p.Catalog.TracksAbsences ? "missing listings warn only"
                : $"absence threshold {p.Sync.MissingModelConfirmations ?? settings.Threshold}"
                  + (p.Diagnostics?.EndpointPricing == "openuncensored" ? " · backend checks" : "");
            var label = p.Enabled ? cache.Catalog(manifest).Label(settings) : "disabled";
            items.Add(new("cache", id, true, $"{label} · auto-disable {policy} · {(state.For(p).Disconnected ? "paused" : "connection untested")}"));
        }
        foreach (var (id, history) in state.Deployments)
            items.Add(new(id, history.Provider, true, $"{history.Route} · {history.Status ?? "sync unknown"}{(history.MissingScope != null ? " · catalog block" : history.OutageBlockedAt != null ? " · outage block" : "")} · verified {history.LastVerified?.ToString("u") ?? "never"}",
                Absences: history.Presence?.Absences ?? 0));
        foreach (var (id, excluded) in state.Exclusions)
            items.Add(new(id, excluded.Provider ?? "", true, "Excluded from sync"));
        foreach (var pending in state.Pending.Values)
            items.Add(new(pending.Target, pending.Provider, true, $"Pending {pending.Action} since {pending.Started:u} · review in Models"));
        var timeline = SyncHistory.Read(settings);
        var last = timeline.Runs.FirstOrDefault(r => r.Full);
        var sync = last != null ? $"last full sync {last.End:u} · {last.Summary}"
            : timeline.Runs.Length == 0 && state.LastSync != null ? $"last sync {state.LastSync:u} · scope unknown"
            : "no recent full sync";
        if (timeline.LastSuccess != null) sync += $" · last successful full sync {timeline.LastSuccess:u}";
        int suspended = state.Deployments.Values.Count(m => m.Review != null);
        return new("status", files.Errors.Count == 0,
            $"Local state · {state.Deployments.Count} with history · {state.Exclusions.Count} excluded · {sync} · {state.Pending.Count} pending · {suspended} suspended", [.. items]);
    }

    public async Task<Report> Doctor(CancellationToken token)
    {
        var files = ProviderFiles.Load(settings.Providers);
        var state = State.Load(settings);
        var items = new List<Outcome>();
        void Check(string target, string message, bool okay = true) => items.Add(new(target, "", okay, message));
        Check("Settings", settings.Configured ? "Verified · valid TOML" : "Unconfigured. Open the console to set up.", settings.Configured);
        Check("State", $"Readable · {state.Deployments.Count} with history · {state.Exclusions.Count} excluded · {state.Pending.Count} pending");
        Check("Runtime", $"{RuntimeInformation.OSDescription} · {RuntimeInformation.ProcessArchitecture} · {Program.Revision}");
        var binary = Environment.ProcessPath!;
        bool installed = binary == "/opt/litectl/litectl";
        if (installed && OperatingSystem.IsLinux())
        {
            bool protectedBinary = (File.GetUnixFileMode(binary) & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) == 0;
            bool linked = new FileInfo("/usr/local/bin/litectl").ResolveLinkTarget(true)?.FullName == binary;
            Check("Installation", protectedBinary && linked ? "Verified link and mode" : "Check binary permissions and symlink", protectedBinary && linked);
        }
        else Check("Installation", "Portable or development build · system link untested");
        try
        {
            var schedule = Cron.Status(settings, binary, await Cron.Read(token));
            Check("Cron", schedule, schedule is "Installed" or "Off");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Check("Cron", Problems.Describe(e), !settings.Get<bool>("schedule.enabled"));
        }
        foreach (var issue in files.Errors) Check("Provider definition", issue, false);
        foreach (var (id, manifest) in files.Providers)
        {
            if (!manifest.Definition.Enabled) { Check(id, "Disabled"); continue; }
            try
            {
                api.CatalogScope(manifest);
                Check(id, "Request configuration verified · network and inference untested");
            }
            catch (ConfigurationError e) { Check(id, e.Message, false); }
        }
        if (settings.Configured)
        {
            try
            {
                progress?.Invoke(new("Reading LiteLLM inventory"));
                var rows = await api.Inventory(token);
                Check("LiteLLM inventory", $"Verified · {rows.Count} visible deployments · complete visibility untested");
                var routes = new Routes(files, state);
                var included = rows.Select(routes.Bind).Where(b => b.Included).ToArray();
                Check("Sync", $"{included.Length} included by provider · {rows.Count - included.Length} skipped");
                var targets = included.Select(b => b.Row.Id).Union(state.Deployments.Keys).ToArray();
                for (int i = 0; i < targets.Length; i++)
                {
                    var id = targets[i];
                    progress?.Invoke(new("Checking model access", rows.FirstOrDefault(r => r.Id == id)?.Alias, i, targets.Length));
                    try
                    {
                        var binding = routes.Bind(await api.Read(id, token));
                        Check(id, binding.Reason, binding.Included || binding.Status == SyncStatus.Paused);
                    }
                    catch (Exception e) when (e is ApiError or ConfigurationError) { Check(id, Problems.Describe(e), false); }
                }
                var used = included.Select(b => b.Row.Credential).OfType<string>().ToHashSet();
                var names = files.Providers.Values.Where(v => v.Definition.Enabled)
                    .SelectMany(v => state.For(v.Definition).All()).Concat(used).Distinct().ToArray();
                progress?.Invoke(new("Checking credential access"));
                var found = await api.Discover(names, token);
                Check("Credential list", found.Listing.ToString() + " · by-name checked separately");
                for (int i = 0; i < names.Length; i++)
                {
                    var name = names[i];
                    progress?.Invoke(new("Checking credential access", Completed: i, Total: names.Length));
                    try
                    {
                        var item = await api.Lookup(name, token);
                        Check(name, $"Named lookup {item.Status} · key contents untested", item.Status == Access.Verified || !used.Contains(name));
                    }
                    catch (Exception e) when (e is ApiError or ConfigurationError) { Check(name, Problems.Describe(e), false); }
                }
            }
            catch (Exception e) when (e is ApiError or ConfigurationError) { Check("LiteLLM", Problems.Describe(e), false); }
        }
        Check("Write grants", "Untested · create, rename, PATCH, block, remove and credential writes");
        Check("Inference", "Untested · no inference traffic sent");
        return new("doctor", items.All(i => i.Success), "Read-only diagnostics", [.. items]);
    }
}
