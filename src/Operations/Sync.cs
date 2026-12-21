using System.Text.Json;

namespace Litectl;

internal sealed partial class Manager
{
    public async Task<Outcome[]> Sync(bool dryRun, IReadOnlySet<string>? selection, CancellationToken token,
        Outcome[]? approved = null)
    {
        if (!settings.Configured) throw new ConfigurationError("Open litectl interactively to set up a gateway first.");
        using var file = dryRun ? null : await Disk.Acquire(settings.Data, token);
        settings.CheckCurrent();
        var state = State.Load(settings);
        var files = Definitions(settings);
        var routes = new Routes(files, state);
        var selected = state.Deployments.Where(p => selection == null || selection.Contains(p.Key)).ToArray();
        List<Outcome> results = [];
        foreach (var missing in selection?.Except(state.Deployments.Keys) ?? [])
            results.Add(new(missing, "", false, "Deployment is no longer managed."));
        if (selected.Length == 0) return [.. results];

        IReadOnlyList<Deployment> rows;
        try { rows = await api.Inventory(token); }
        catch (Exception error) when (error is ApiError or ConfigurationError)
        {
            results.AddRange(selected.Select(x => new Outcome(x.Key, x.Value.Provider, false, Problems.Describe(error))));
            return [.. results];
        }

        // A recent registry may confirm an unchanged name. Its absence must never prevent sync.
        var registry = new BrowseCache(settings, api).Names();
        var names = registry.Data == null || registry.Stale(settings) ? null : new Resolver(registry.Data);

        foreach (var group in selected.GroupBy(pair => pair.Value.Provider))
        {
            var providerId = group.Key;
            CatalogRead read;
            try
            {
                var manifest = Enabled(files, providerId);
                var provider = manifest.Definition;
                if (!provider.Sync.Enabled || state.For(provider).Disconnected)
                    throw new ConfigurationError("Reconciliation suspended for this provider.");
                var scope = api.CatalogScope(manifest);
                if (!(provider.Sync.AutoDisableMissingModels ?? settings.AutoDisable))
                    foreach (var (id, owner) in group) state.Deployments[id] = owner with { Presence = null };
                var snapshot = await api.Catalog(provider, token);
                read = CatalogRead.Evaluate(manifest, scope, snapshot, state);
            }
            catch (Exception e) when (e is ConfigurationError or ApiError)
            {
                foreach (var (id, _) in group) Failure(id, providerId, e);
                continue;
            }
            foreach (var (id, _) in group)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var row = rows.SingleOrDefault(r => r.Id == id);
                    if (row == null)
                        throw Suspend(id, "Deployment missing or outside inventory visibility. Review ownership.");
                    var binding = routes.Bind(row);
                    if (binding.Ownership != Ownership.Managed) throw Suspend(id, binding.Reason);
                    var owner = binding.Owner!;
                    if (binding.Lookup(read.Catalog) != owner.Route && read.Catalog.ObservedIds.Contains(row.Model))
                        throw Suspend(id, "Upstream identity is now ambiguous.");
                    var result = await Reconcile(row, owner, read);
                    results.Add(result);
                }
                catch (Exception e) when (e is ConfigurationError or ApiError)
                {
                    Failure(id, providerId, e);
                }
            }
        }
        state.LastSync = DateTimeOffset.UtcNow;
        if (!dryRun) state.Save(settings);
        return [.. results];

        ConfigurationError Suspend(string id, string reason)
        {
            if (!state.Pending.ContainsKey(id))
                state.Deployments[id] = state.Deployments[id] with { Review = reason, Presence = null };
            return new ConfigurationError(reason);
        }

        void Failure(string id, string providerId, Exception e)
        {
            var message = Problems.Describe(e);
            results.Add(new(id, providerId, false, message));
            state.Deployments[id] = state.Deployments[id] with { Status = message };
        }

        async Task<Outcome> Reconcile(Deployment row, Managed original, CatalogRead read)
        {
            var availability = read.Check(original, row, settings);
            var provider = read.Manifest.Definition;
            var model = read.Catalog.Exact(original.Route);
            if (model != null) model = await api.Details(provider, model, token);
            var changes = Changes.Build(row, original.Name, model);
            Offering? promotion = null;
            if (names != null && model != null)
            {
                var candidate = names.Resolve(provider, model);
                var known = state.Apply(candidate);
                if (known.Suggested != null)
                    changes = changes with { Notes = [.. changes.Notes, "Identity changed. Review in Settings. Public name preserved."] };
                else if (original.Name.Provisional && !candidate.Name.Provisional &&
                    (original.Name with { Provisional = false }) == candidate.Name)
                    promotion = candidate;
            }
            bool patch = changes.Delta.Length > 0;
            string action = availability.ShouldBlock ? (patch ? "update and disable" : "disable") : patch ? "update" : "unchanged";
            string status = action + " · " + availability.Message;
            var projection = new Outcome(row.Id, original.Provider, true, status, changes.Delta, changes.Notes,
                availability.Owner.Presence?.Absences ?? 0, row.Alias);
            if (dryRun) return projection;
            if (approved != null && !approved.Any(a => a.Target == row.Id && JsonSerializer.Serialize(a) == JsonSerializer.Serialize(projection)))
                throw new ConfigurationError(Changed);

            var owner = availability.Owner with { Status = status, LastVerified = DateTimeOffset.UtcNow };
            if (promotion != null)
            {
                state.Decisions[promotion.Key] = new(promotion.Name, promotion.Name, State.Evidence(promotion));
                owner = owner with { Name = promotion.Name };
            }
            if (patch)
            {
                var update = new Plan(new(ActionKind.Sync, row.Id), row, owner, row.Alias, changes, [], read.Scope);
                await Write(state, update, token);
            }
            if (availability.ShouldBlock)
            {
                var siblings = rows.Where(r => r.Id != row.Id && r.Alias.Equals(row.Alias, StringComparison.OrdinalIgnoreCase)).ToArray();
                var current = patch ? await api.Read(row.Id, token) : row;
                if (current.Blocked != false || current.Alias != row.Alias || Routes.Fingerprint(current) != original.Fingerprint)
                    throw new ConfigurationError("Block skipped. Target changed since inspection.");
                var disable = new Plan(new(ActionKind.AutoDisable, row.Id), current, owner, row.Alias, Changes.None, siblings, read.Scope);
                await Write(state, disable, token);
            }
            else if (!patch) state.Deployments[row.Id] = owner;
            return projection;
        }
    }
}
