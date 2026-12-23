using System.Text.Json;

namespace Litectl;

internal sealed partial class Manager
{
    private sealed record SyncTarget(Deployment Row, SyncRecord History, CatalogRead Read, CatalogModel? Model,
        ModelName? Name, bool Review);

    public async Task<Outcome[]> Sync(bool dryRun, IReadOnlySet<string>? selection, CancellationToken token,
        Outcome[]? approved = null, string? providerId = null, bool full = false, bool scheduled = false)
    {
        if (!settings.Configured) throw new ConfigurationError("Open litectl interactively to set up a gateway first.");
        using var file = dryRun ? null : await Disk.Acquire(settings.Data, token);
        settings.CheckCurrent();
        var state = State.Load(settings);
        List<Outcome> results = [];
        var watch = System.Diagnostics.Stopwatch.StartNew();
        bool finished = false;
        try
        {
            var output = await ExecuteSync(state, dryRun, selection, token, approved, providerId, results);
            finished = true;
            return output;
        }
        finally
        {
            if (!dryRun)
            {
                full |= selection == null && providerId == null;
                var scope = full ? "All models" : providerId ?? $"{selection!.Count} selected";
                if (approved != null) results.AddRange(approved.Where(r => !r.Success));
                SyncHistory.Record(settings, scope, full, scheduled, watch.Elapsed, results, finished);
            }
        }
    }

    private async Task<Outcome[]> ExecuteSync(State state, bool dryRun, IReadOnlySet<string>? selection,
        CancellationToken token, Outcome[]? approved, string? providerId, List<Outcome> results)
    {
        var files = Definitions(settings);
        var routes = new Routes(files, state);

        // Live inventory determines eligibility. History is evidence about a route, never an allowlist.
        progress?.Invoke(new("Reading LiteLLM inventory"));
        var rows = await api.Inventory(token);
        var visible = rows.ToDictionary(r => r.Id, routes.Bind);
        var targets = selection ?? visible.Keys.Concat(state.Deployments.Keys)
            .Concat(state.Pending.Where(p => p.Value.Action is not (ActionKind.CreateKey or ActionKind.UpdateKey))
                .Select(p => p.Key)).ToHashSet();
        List<Binding> included = [];
        foreach (string id in targets)
        {
            state.Deployments.TryGetValue(id, out var history);
            if (providerId != null && (visible.GetValueOrDefault(id)?.Provider?.Id ?? history?.Provider) != providerId)
            {
                if (selection != null) Failure(id, providerId, Changed);
                continue;
            }
            if (!visible.TryGetValue(id, out var binding))
            {
                Failure(id, history?.Provider ?? "", "Missing or outside inventory visibility. Review in Models.", suspend: true);
                continue;
            }
            // Observing a manual enable ends ownership even if the catalog subsequently fails.
            if (binding.Row.Blocked == false && history?.OutageBlockedAt != null && !state.Pending.ContainsKey(id))
            {
                state.Deployments[id] = history = history with { AutoBlocked = false, OutageBlockedAt = null, MissingScope = null, Presence = null };
                binding = binding with { History = history };
            }
            if (binding.Included) { included.Add(binding); continue; }
            if (binding.Status == SyncStatus.Review || history != null && binding.Status == SyncStatus.Unsupported)
                Failure(id, history?.Provider ?? "", binding.Reason, suspend: true);
            else if (selection != null)
                Failure(id, binding.Provider?.Id ?? "", binding.Reason);
            if (history != null && binding.Status == SyncStatus.Paused)
                state.Deployments[id] = history with { Presence = null };
        }

        var cache = new BrowseCache(settings, api);
        var registry = cache.Names();
        var crossCheck = files.Providers.TryGetValue("openrouter", out var router) && router.Definition.Enabled
            ? cache.Catalog(router).Data : null;
        var names = registry.Data == null || registry.Stale(settings) ? null : new Resolver(registry.Data, crossCheck);
        if (names == null && included.Any(b => b.History?.Name == null))
        {
            // Don't write the browse cache, including in a dry run. A registry outage never stops metadata sync.
            progress?.Invoke(new("Reading model names", "models.dev"));
            try { names = new Resolver(Registry.Parse(await api.Registry(token)), crossCheck); }
            catch (Exception e) when (e is ApiError or ConfigurationError) { }
        }

        // Saved decisions can still be checked against provider evidence during a registry outage.
        names ??= new Resolver(Registry.Empty, crossCheck);
        List<SyncTarget> ready = [];
        var groups = included.GroupBy(b => b.Provider!.Id).ToArray();
        int providerIndex = 0, checkedModels = 0;
        foreach (var group in groups)
        {
            var manifest = Enabled(files, group.Key);
            var provider = manifest.Definition;
            providerIndex++;
            progress?.Invoke(new("Reading provider catalogs", $"{provider.DisplayName} · provider {providerIndex} of {groups.Length}"));
            CatalogRead read;
            try
            {
                if (!(provider.Sync.AutoDisableMissingModels ?? settings.AutoDisable))
                    foreach (var b in group)
                        if (b.History != null) state.Deployments[b.Row.Id] = b.History with { Presence = null };
                var scope = api.CatalogScope(manifest);
                read = CatalogRead.Evaluate(manifest, scope, await api.Catalog(provider, token, forSync: true), state);
            }
            catch (Exception e) when (e is ConfigurationError or ApiError)
            {
                checkedModels += group.Count();
                foreach (var b in group) Failure(b.Row.Id, group.Key, Problems.Describe(e));
                continue;
            }
            foreach (var binding in group)
            {
                token.ThrowIfCancellationRequested();
                var row = binding.Row;
                progress?.Invoke(new("Checking capabilities and pricing", row.Alias, checkedModels, included.Count));
                checkedModels++;
                try
                {
                    var route = binding.Lookup(read.Catalog);
                    if (binding.History != null && binding.History.Route != route && read.Catalog.ObservedIds.Contains(row.Model))
                    {
                        Failure(row.Id, group.Key, "Upstream identity is now ambiguous.", suspend: true);
                        continue;
                    }
                    var history = binding.History ?? new SyncRecord(provider.Id, route, row.Credential,
                        Routes.Fingerprint(row), null, DateTimeOffset.UtcNow);
                    ready.Add(await Resolve(row, history, read));
                }
                catch (Exception e) when (e is ConfigurationError or ApiError)
                {
                    Failure(row.Id, group.Key, Problems.Describe(e));
                }
            }
        }
        var titles = new DisplayTitles(settings, visible.Values, ready.Where(t => t.Name != null)
            .Select(t => (t.Row.Id, DisplayTitles.BaseTitle(t.Name!.Title, t.Read.Manifest.Definition))));
        int completed = 0;
        foreach (var target in ready)
        {
            token.ThrowIfCancellationRequested();
            progress?.Invoke(new(dryRun ? "Preparing changes" : "Applying and verifying changes",
                target.Row.Alias, completed, ready.Count));
            try { results.Add(await Reconcile(target)); }
            catch (Exception e) when (e is ConfigurationError or ApiError)
            {
                Failure(target.Row.Id, target.History.Provider, Problems.Describe(e));
            }
            completed++;
        }
        state.LastSync = DateTimeOffset.UtcNow;
        if (!dryRun)
        {
            progress?.Invoke(new("Saving sync history"));
            state.Save(settings);
        }
        return [.. results];

        void Failure(string id, string providerId, string message, bool suspend = false)
        {
            results.Add(new(id, providerId, false, message, Alias: visible.GetValueOrDefault(id)?.Row.Alias));
            if (!state.Pending.ContainsKey(id) && state.Deployments.TryGetValue(id, out var history))
                state.Deployments[id] = suspend ? history with { Status = message, Review = message, Presence = null }
                    : history with { Status = message };
        }

        async Task<SyncTarget> Resolve(Deployment row, SyncRecord original, CatalogRead read)
        {
            var provider = read.Manifest.Definition;
            var model = read.Catalog.Exact(original.Route);
            if (model is { Expired: false }) model = await api.Details(provider, model, token);

            // A previously accepted title remains authoritative. On discovery, take only a definite match.
            var title = original.Name;
            var candidate = model == null ? null : names.Resolve(provider, model);
            // A selectable suffix can establish a title, never limits, prices or absence.
            if (model == null && title == null && provider.Variants?.Any(v =>
                v.Selectable && original.Route.EndsWith(v.Suffix, StringComparison.Ordinal)) == true)
                candidate = names.List(provider, read.Catalog).FirstOrDefault(o => o.Synthetic && o.Route == original.Route);
            var known = candidate == null ? null : state.Apply(candidate);
            bool review = known?.Suggested != null;
            if (known is { ConfirmIdentity: false } && ModelName.Valid(known.Name.Id, known.Name.Title))
            {
                if (title == null || state.Equivalent(title, known.Name)) title = known.Name;
                else review = true;
            }
            return new(row, original, read, model, title, review);
        }

        async Task<Outcome> Reconcile(SyncTarget target)
        {
            var (row, original, read, model, title, review) = target;
            var availability = read.Check(original, row, settings, model);
            var display = title == null ? null : titles.Format(title.Title, read.Manifest.Definition);
            var changes = availability.ShouldRemove || availability.ChangesBlock ? Changes.None : Changes.Build(row, display, model, settings.ExposeTemperature);
            if (!availability.ShouldRemove && (review || title == null))
                changes = changes with { Notes = [.. changes.Notes, review
                    ? "Identity changed. Review the name in Models. Public alias preserved."
                    : "No confirmed title. Existing name and alias preserved."] };

            bool patch = changes.Delta.Length > 0;
            var kind = availability.ShouldRemove ? SyncAction.Remove : availability.ShouldBlock ? SyncAction.Disable
                : availability.ChangesBlock ? SyncAction.Enable : patch ? SyncAction.Update : SyncAction.Unchanged;
            string action = kind == SyncAction.Remove ? "remove permanently" : kind.ToString().ToLowerInvariant();
            string status = action + " · " + availability.Message;
            var projection = new Outcome(row.Id, original.Provider, true, status, changes.Delta, changes.Notes,
                availability.History.Presence?.Absences ?? 0, row.Alias)
            {
                Action = kind,
                ModelTitle = display ?? Deployment.Text(row.Info, Metadata.DisplayNameField),
                RateSummary = model is { Expired: false } && changes.Notes.Contains(EndpointPrices.Estimate)
                    ? EndpointPrices.Summary(model.Pricing) : null,
                PreviewKey = Disk.Hash(JsonSerializer.Serialize(new
                {
                    original.Fingerprint, original.Route, read.Scope, row.Blocked,
                    original.OutageBlockedAt, original.MissingScope,
                    Siblings = availability.ChangesBlock || availability.ShouldRemove
                        ? Routes.Siblings(rows, row).OrderBy(r => r.Id, StringComparer.Ordinal)
                            .Select(r => new { r.Id, Hash = Routes.Sibling(r) }).ToArray()
                        : null
                }))
            };
            if (dryRun) return projection;
            if (approved != null && !approved.Any(a => a.Target == row.Id && a.PreviewKey == projection.PreviewKey
                && JsonSerializer.Serialize(a) == JsonSerializer.Serialize(projection)))
                throw new ConfigurationError(Changed);

            if (availability.ShouldRemove)
            {
                var remove = new Plan(new(ActionKind.Remove, row.Id, original.Provider), row, original, row.Alias,
                    Changes.None, Routes.Siblings(rows, row), read.Scope);
                await Write(state, remove, token, retirement: true);
                return projection;
            }

            var history = availability.History with { Name = title, Status = status, LastVerified = DateTimeOffset.UtcNow };
            if (patch)
            {
                var update = new Plan(new(ActionKind.Sync, row.Id), row, history, row.Alias, changes, [], read.Scope);
                await Write(state, update, token);
            }
            else if (availability.ChangesBlock)
            {
                var transition = new Plan(new(availability.OutageAction ?? ActionKind.AutoDisable, row.Id), row, history, row.Alias,
                    Changes.None, Routes.Siblings(rows, row), read.Scope);
                await Write(state, transition, token);
            }
            else state.Deployments[row.Id] = history;
            return projection;
        }
    }
}
