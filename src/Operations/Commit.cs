using System.Net;

namespace Litectl;

internal sealed partial class Manager
{
    // The interactive caller only passes previews the operator confirmed. No prompts under the lock.
    public async Task<Outcome[]> Commit(Plan[] approved, CancellationToken token)
    {
        if (approved.Length == 0) return [];
        if (approved.Length > 1 && approved.Any(p => p.Kind != ActionKind.Rename)
            || approved.Select(p => p.Id).Distinct().Count() != approved.Length)
            throw new ConfigurationError("Only distinct name changes can be committed in a batch.");
        using var file = await Disk.Acquire(settings.Data, token);
        settings.CheckCurrent();
        var state = State.Load(settings);
        var fresh = await Preview(approved.Select(p => p.Intent), token);
        List<Outcome> results = [];
        for (int i = 0; i < approved.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var plan = approved[i];
            progress?.Invoke(new("Applying and verifying changes", plan.Alias, i, approved.Length));
            try
            {
                if (fresh[i].Plan is not { } current || !plan.Same(current))
                    throw new ConfigurationError(fresh[i].Problem ?? Changed);
                await Write(state, current, token);
                results.Add(new(plan.Id, plan.Provider, true, plan.Kind + " verified", plan.Changes.Delta));
            }
            catch (Exception e) when (e is ApiError or ConfigurationError)
            {
                results.Add(new(plan.Id, plan.Provider, false, Problems.Describe(e)));
            }
        }
        return [.. results];
    }

    // A reversible local preference. No provider request, credential change or LiteLLM write.
    public async Task SetSync(Binding expected, bool include, CancellationToken token)
    {
        using var file = await Disk.Acquire(settings.Data, token);
        settings.CheckCurrent();
        var state = State.Load(settings);
        var live = await api.Read(expected.Row.Id, token);
        var current = new Routes(Definitions(settings), state).Bind(live);
        if (!current.CanToggle || current.Included == include || expected.Status != current.Status
            || current.Provider?.Id != expected.Provider?.Id || !Changes.Same(expected.Row, live))
            throw new ConfigurationError(Changed);
        if (include) state.Exclusions.Remove(live.Id);
        else state.Exclude(live, current.Provider!.Id);
        state.Save(settings);
    }

    public async Task KeepDisabled(Binding expected, CancellationToken token)
    {
        using var file = await Disk.Acquire(settings.Data, token);
        settings.CheckCurrent();
        var state = State.Load(settings);
        var live = await api.Read(expected.Row.Id, token);
        var current = new Routes(Definitions(settings), state).Bind(live);
        if (!current.Included || live.Blocked != true || current.History?.OutageBlockedAt == null
            || current.History != expected.History || !Changes.Same(expected.Row, live))
            throw new ConfigurationError(Changed);
        state.Deployments[live.Id] = current.History with
        {
            AutoBlocked = false, OutageBlockedAt = null, MissingScope = null, Status = "Kept disabled manually"
        };
        state.Save(settings);
    }

    private async Task Write(State state, Plan plan, CancellationToken token, bool retirement = false)
    {
        var id = plan.Id;
        var history = plan.History;
        var create = plan.Kind == ActionKind.Add;
        var path = plan.Kind == ActionKind.Path;
        var remove = plan.Kind == ActionKind.Remove;
        var providerChange = plan.Kind is ActionKind.PauseModel or ActionKind.ResumeModel;
        var block = providerChange || plan.Kind is ActionKind.Enable or ActionKind.Disable or ActionKind.AutoDisable
            or ActionKind.OutageDisable or ActionKind.CatalogDisable or ActionKind.OutageRecover;
        if (state.Pending.ContainsKey(id)) throw new ConfigurationError("Review the pending write before continuing.");

        settings.CheckCurrent();
        var files = remove && !retirement ? ProviderFiles.Load(settings.Providers) : Definitions(settings);
        var routes = new Routes(files, state);
        if (!remove || retirement)
        {
            var provider = Enabled(files, plan.Provider);
            string scope = path || providerChange || plan.Kind is ActionKind.Enable or ActionKind.Disable
                ? Disk.Hash(provider.Unresolved) : api.CatalogScope(provider);
            if (scope != plan.Scope) throw new ConfigurationError(Changed);
        }
        IReadOnlyList<Deployment>? inventory = null;
        if (path || create || remove || block || plan.Offer != null)
        {
            inventory = await api.Inventory(token);
            if ((path || plan.Offer != null) && inventory.Any(r => r.Id != id && r.Alias.Equals(plan.Alias, StringComparison.OrdinalIgnoreCase)))
                throw new ConfigurationError("Alias in use. " + Changed);
            if (path || block || remove)
            {
                var siblings = Routes.Siblings(inventory, plan.Row);
                if (siblings.Length != plan.Siblings.Length || !plan.Siblings.All(s => siblings.Any(r => Changes.Same(s, r))))
                    throw new ConfigurationError("Siblings changed. " + Changed);
            }
        }

        if (create)
        {
            var offer = plan.Offer!;
            if (inventory!.Any(row => row.Id == id ||
                (Routes.Matches(row, offer.Provider, offer.Route) || !offer.Synthetic && offer.Model.AliasIds.Any(a =>
                    Routes.Matches(row, offer.Provider, a)))
                && (routes.Bind(row).Provider?.Id == offer.Provider.Id || row.Credential == plan.Row.Credential)))
                throw new ConfigurationError("An equivalent deployment may exist. " + Changed);
            await api.VerifyCredential(plan.Row.Credential!, token);
        }
        else
        {
            var current = await api.Read(id, token);
            if (!Changes.Same(plan.Row, current)) throw new ConfigurationError(Changed);
            if (remove)
            {
                if (retirement && (!settings.AutoRemoveRetired || routes.Bind(current) is not { Included: true } bound
                    || bound.Provider?.Id != plan.Provider)) throw new ConfigurationError(Changed);
                if (!current.CanRemove || !inventory!.Any(r => Changes.Same(current, r))) throw new ConfigurationError(Changed);
            }
            else
            {
                var bound = providerChange ? routes.BindForPause(current) : routes.Bind(current);
                if (plan.Kind == ActionKind.OutageRecover &&
                    (current.Blocked != true || bound.History?.OutageBlockedAt == null
                     || bound.History.OutageBlockedAt != history?.OutageBlockedAt || bound.History.MissingScope != history.MissingScope
                     || state.ProviderBlocks.ContainsKey(id)))
                    throw new ConfigurationError(Changed);
                var manualBlock = providerChange || plan.Kind is ActionKind.Enable or ActionKind.Disable;
                if (bound.Provider?.Id != plan.Provider || !(manualBlock ? bound.CanToggle : bound.Included))
                    throw new ConfigurationError(Changed);
            }
        }

        // Deletion never requires managing the provider or its key. Verify retention when lookup is granted.
        bool checkCredential = remove && plan.Row.Credential is { } name && NamedCredential.Valid(name)
            && (await api.Lookup(name, token)).Status == Access.Verified;
        var pending = new Pending(plan.Kind, id, plan.Provider, plan.Row.Credential, DateTimeOffset.UtcNow,
            history, plan.Alias, plan.Blocked, plan.Changes.Desired,
            path || block || remove ? plan.Siblings.ToDictionary(r => r.Id, Routes.Sibling) : null, plan.Decision,
            Routes.Fingerprint(plan.Row));

        if (!create && !remove && !block && plan.Row.Alias == plan.Alias && plan.Changes.Delta.Length == 0)
        {
            Complete(state, pending);
            return;
        }

        token.ThrowIfCancellationRequested();
        state.Pending.Add(id, pending);
        state.Save(settings);
        try
        {
            if (create) await api.Create(plan.Changes.Payload(plan.Row, plan.Alias, true), token);
            else if (block) await api.SetBlocked(id, plan.Blocked!.Value, token);
            else if (remove) await api.DeleteDeployment(id, token);
            else if (path) await api.Patch(id, new { model_name = plan.Alias }, token);
            else await api.Patch(id, plan.Changes.Payload(plan.Row, plan.Alias, false), token);
        }
        catch (ApiError e) when (!e.MayHaveCommitted)
        {
            state.Pending.Remove(id);
            state.Save(settings);
            throw;
        }
        if (remove)
        {
            var after = await api.Inventory(token);
            if (after.Any(row => row.Id == id) || inventory!.Any(before => before.Id != id && !after.Any(row => row.Id == before.Id)))
                throw new ConfigurationError("Removal could not be verified from inventory. Review the pending action.");
            try
            {
                if ((await api.Inventory(token, id)).Count > 0) throw new ConfigurationError("Deleted target is still visible.");
            }
            catch (ApiError e) when (e.Status is HttpStatusCode.BadRequest or HttpStatusCode.NotFound) { }
            if (checkCredential) await api.VerifyCredential(plan.Row.Credential!, token);
            VerifySiblings(pending, after);
        }
        else await Verify(pending, token, path ? plan.Row : null);
        Complete(state, pending);
    }

    private static void VerifySiblings(Pending pending, IReadOnlyList<Deployment> rows)
    {
        foreach (var (id, hash) in pending.Siblings ?? [])
            if (!rows.Any(r => r.Id == id && (pending.Fingerprint == null ? Routes.LegacySibling(r) : Routes.Sibling(r)) == hash))
                throw new ConfigurationError("Sibling verification failed. Check LiteLLM before continuing.");
    }

    private async Task Verify(Pending pending, CancellationToken token, Deployment? before = null)
    {
        var saved = await api.Read(pending.Target, token);
        if (before != null && !Changes.Same(before with { Alias = pending.Alias! }, saved)
            || !saved.CanWrite || Routes.Fingerprint(saved) != (pending.Fingerprint ?? pending.History?.Fingerprint)
            || saved.Alias != pending.Alias || pending.Blocked != null && saved.Blocked != pending.Blocked
            || saved.Provider != null && saved.Provider != pending.Provider
            || pending.Fields!.Any(p => !Changes.Equal(Changes.Current(saved, p.Key), p.Value, p.Key)))
            throw new ConfigurationError("Read-back differed from the plan. Check the pending action in Models.");
        if (pending.Siblings?.Count > 0) VerifySiblings(pending, await api.Inventory(token));
    }

    private void Complete(State state, Pending pending)
    {
        if (pending.Action == ActionKind.PauseModel)
            state.ProviderBlocks[pending.Target] = new(pending.Provider, pending.Fingerprint!);
        if (pending.Action == ActionKind.ResumeModel) state.ProviderBlocks.Remove(pending.Target);
        if (pending.Action == ActionKind.Remove)
            state.Forget(pending.Target);
        else if (pending.History is { } history)
        {
            if (history.Since == default) history = history with { Since = pending.Started };
            if (pending.Action == ActionKind.Enable) history = history with { Presence = null, AutoBlocked = false, OutageBlockedAt = null, MissingScope = null, Status = "Enabled manually" };
            if (pending.Action == ActionKind.Disable) history = history with { AutoBlocked = false, OutageBlockedAt = null, MissingScope = null, Status = "Disabled manually" };
            if (pending.Action is ActionKind.AutoDisable or ActionKind.OutageDisable or ActionKind.CatalogDisable)
                history = history with
                {
                    AutoBlocked = true,
                    OutageBlockedAt = pending.Action == ActionKind.AutoDisable ? null : pending.Started,
                    MissingScope = pending.Action == ActionKind.CatalogDisable ? pending.History!.Presence!.Scope : null
                };
            if (pending.Action == ActionKind.OutageRecover)
                history = history with { AutoBlocked = false, OutageBlockedAt = null, MissingScope = null, Status = "Automatically re-enabled" };
            if (pending.Decision != null) state.Decisions[Registry.Key(history.Provider, history.Route)] = pending.Decision;
            state.Deployments[pending.Target] = history;
        }
        state.Pending.Remove(pending.Target);
        state.Save(settings);
    }

    public async Task<string> ResetHistory(string id, SyncRecord prior, Deployment? expected, CancellationToken token)
    {
        using var file = await Disk.Acquire(settings.Data, token);
        settings.CheckCurrent();
        var state = State.Load(settings);
        if (prior != state.Deployments.GetValueOrDefault(id) || state.Pending.ContainsKey(id))
            throw new ConfigurationError(Changed);
        var row = (await api.Inventory(token)).SingleOrDefault(r => r.Id == id);
        if (row == null ? expected != null : expected == null || !Changes.Same(row, expected)
            || !Changes.Same(row, await api.Read(id, token))) throw new ConfigurationError(Changed);
        if (prior.Review == null && (row == null || new Routes(Definitions(settings), state).Bind(row).Status != SyncStatus.Review))
            throw new ConfigurationError(Changed);
        state.Forget(id);
        if (row != null) state.Exclude(row, prior.Provider);
        state.Save(settings);
        return row == null ? "Cleared local history. No gateway changes."
            : "Old history cleared. This route stays excluded until you include it in sync.";
    }

    public async Task<string> Recover(string id, Pending expected, bool relinquish, CancellationToken token)
    {
        using var file = await Disk.Acquire(settings.Data, token);
        settings.CheckCurrent();
        var state = State.Load(settings);
        if (!state.Pending.TryGetValue(id, out var pending)
            || System.Text.Json.JsonSerializer.Serialize(pending) != System.Text.Json.JsonSerializer.Serialize(expected))
            throw new ConfigurationError(Changed);
        if (pending.Action is ActionKind.CreateKey or ActionKind.UpdateKey)
        {
            var result = await api.Lookup(pending.Target, token);
            if (result.Status is not (Access.Verified or Access.Missing)) throw new ConfigurationError("Cannot verify the named credential.");
            if (!relinquish) return $"Name {result.Status}. Secret contents unverified. Check in LiteLLM before clearing.";
        }
        else if (!relinquish)
        {
            if (pending.Action == ActionKind.Remove)
            {
                var rows = await api.Inventory(token);
                VerifySiblings(pending, rows);
                return rows.Any(r => r.Id == id) ? "Deployment still visible. Review it in LiteLLM."
                    : "No visible deployment. The delete acknowledgement is missing. Review before clearing.";
            }
            await Verify(pending, token);
            Complete(state, pending);
            return "Read-back matches the approved plan. Write verified.";
        }
        else
        {
            var current = (await api.Inventory(token)).SingleOrDefault(r => r.Id == id);
            state.Forget(id);
            if (current != null) state.Exclude(current, pending.Provider.Length == 0 ? null : pending.Provider);
        }
        state.Pending.Remove(id);
        state.Save(settings);
        return "Cleared locally. No LiteLLM changes. Any surviving deployment is excluded from sync.";
    }
}
