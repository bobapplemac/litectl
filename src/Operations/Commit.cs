using System.Net;

namespace Litectl;

internal sealed partial class Manager
{
    // The interactive caller only passes previews the operator confirmed. No prompts under the lock.
    public async Task<Outcome[]> Commit(Plan[] approved, CancellationToken token)
    {
        if (approved.Length == 0) return [];
        if (approved.Length > 1 && approved.Any(p => p.Kind != ActionKind.Adopt)
            || approved.Select(p => p.Id).Distinct().Count() != approved.Length)
            throw new ConfigurationError("Only distinct adoptions can be committed in a batch.");
        using var file = await Disk.Acquire(settings.Data, token);
        settings.CheckCurrent();
        var state = State.Load(settings);
        var fresh = await Preview(approved.Select(p => p.Intent), token);
        List<Outcome> results = [];
        for (int i = 0; i < approved.Length; i++)
        {
            var plan = approved[i];
            try
            {
                if (fresh[i].Plan is not { } current || !plan.Same(current))
                    throw new ConfigurationError(fresh[i].Problem ?? Changed);
                await Write(state, current, token);
                results.Add(new(plan.Id, plan.Owner.Provider, true, plan.Kind + " verified", plan.Changes.Delta));
            }
            catch (Exception e) when (e is ApiError or ConfigurationError)
            {
                results.Add(new(plan.Id, plan.Owner.Provider, false, Problems.Describe(e)));
            }
        }
        return [.. results];
    }

    private async Task Write(State state, Plan plan, CancellationToken token)
    {
        var id = plan.Id;
        var owner = plan.Owner;
        var create = plan.Kind == ActionKind.Add;
        var remove = plan.Kind == ActionKind.Remove;
        var block = plan.Kind is ActionKind.Enable or ActionKind.Disable or ActionKind.AutoDisable;
        if (state.Pending.ContainsKey(id)) throw new ConfigurationError("Review the pending write before continuing.");

        settings.CheckCurrent();
        var files = Definitions(settings);
        var provider = Enabled(files, owner.Provider);
        var routes = new Routes(files, state);
        string scope = plan.Kind is ActionKind.Release or ActionKind.Enable or ActionKind.Disable or ActionKind.Remove
            ? Disk.Hash(provider.Unresolved) : api.CatalogScope(provider);
        if (scope != plan.Scope) throw new ConfigurationError(Changed);
        IReadOnlyList<Deployment>? inventory = null;
        if (create || remove || block || plan.Offer != null)
        {
            inventory = await api.Inventory(token);
            if (plan.Offer != null && inventory.Any(r => r.Id != id && r.Alias.Equals(plan.Alias, StringComparison.OrdinalIgnoreCase)))
                throw new ConfigurationError("Alias in use. " + Changed);
            if (block || remove)
            {
                var siblings = inventory.Where(r => r.Id != id && r.Alias.Equals(plan.Alias, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (siblings.Length != plan.Siblings.Length || !plan.Siblings.All(s => siblings.Any(r => Changes.Same(s, r))))
                    throw new ConfigurationError("Siblings changed. " + Changed);
            }
        }

        if (create)
        {
            if (inventory!.Any(row => row.Id == id ||
                (Routes.Matches(row, provider.Definition, owner.Route) || plan.Offer!.Model.AliasIds.Any(a =>
                    Routes.Matches(row, provider.Definition, a)) && !plan.Offer.Synthetic)
                && (routes.Bind(row).Provider?.Id == owner.Provider || row.Credential == owner.Credential)))
                throw new ConfigurationError("An equivalent deployment may exist. " + Changed);
            await api.VerifyCredential(owner.Credential!, token);
        }
        else
        {
            var current = await api.Read(id, token);
            var bound = routes.Bind(current);
            if (!Changes.Same(plan.Row, current) || bound.Provider?.Id != owner.Provider
                || bound.Ownership != (plan.Kind == ActionKind.Adopt ? Ownership.Unmanaged : Ownership.Managed))
                throw new ConfigurationError(Changed);
        }

        if (plan.Kind == ActionKind.Release)
        {
            state.Deployments.Remove(id);
            state.Save(settings);
            return;
        }
        if (remove && owner.Credential != null) await api.VerifyCredential(owner.Credential, token);
        var pending = new Pending(plan.Kind, id, owner.Provider, owner.Credential, DateTimeOffset.UtcNow,
            owner, plan.Alias, plan.Blocked, plan.Changes.Desired,
            block || remove ? plan.Siblings.ToDictionary(r => r.Id, Routes.Sibling) : null, plan.Decision);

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
            if (owner.Credential != null) await api.VerifyCredential(owner.Credential, token);
            VerifySiblings(pending, after);
        }
        else await Verify(pending, token);
        Complete(state, pending);
    }

    private static void VerifySiblings(Pending pending, IReadOnlyList<Deployment> rows)
    {
        foreach (var (id, hash) in pending.Siblings ?? [])
            if (!rows.Any(r => r.Id == id && Routes.Sibling(r) == hash))
                throw new ConfigurationError("Sibling verification failed. Check LiteLLM before continuing.");
    }

    private async Task Verify(Pending pending, CancellationToken token)
    {
        var saved = await api.Read(pending.Target, token);
        if (!saved.CanWrite || Routes.Fingerprint(saved) != pending.Owner!.Fingerprint
            || saved.Alias != pending.Alias || pending.Blocked != null && saved.Blocked != pending.Blocked
            || saved.Provider != null && saved.Provider != pending.Provider
            || pending.Fields!.Any(p => !Changes.Equal(Changes.Current(saved, p.Key), p.Value, p.Key)))
            throw new ConfigurationError("Read-back differed from the plan. Check the pending action in Deployments.");
        if (pending.Siblings?.Count > 0) VerifySiblings(pending, await api.Inventory(token));
    }

    private void Complete(State state, Pending pending)
    {
        var owner = pending.Owner!;
        if (pending.Action == ActionKind.Remove)
            state.Deployments.Remove(pending.Target);
        else
        {
            if (owner.Since == default) owner = owner with { Since = pending.Started };
            if (pending.Action == ActionKind.Enable) owner = owner with { Presence = null, AutoBlocked = false, Status = "Enabled manually" };
            if (pending.Action == ActionKind.Disable) owner = owner with { AutoBlocked = false, Status = "Disabled manually" };
            if (pending.Action == ActionKind.AutoDisable) owner = owner with { AutoBlocked = true, Status = "Disabled after confirmed absences" };
            if (pending.Decision != null) state.Decisions[Registry.Key(owner.Provider, owner.Route)] = pending.Decision;
            state.Deployments[pending.Target] = owner;
        }
        state.Pending.Remove(pending.Target);
        state.Save(settings);
    }

    public async Task<string> Relinquish(string id, Managed prior, Deployment? expected, CancellationToken token)
    {
        using var file = await Disk.Acquire(settings.Data, token);
        settings.CheckCurrent();
        var state = State.Load(settings);
        if (prior.Review == null || prior != state.Deployments.GetValueOrDefault(id) || state.Pending.ContainsKey(id))
            throw new ConfigurationError(Changed);
        var row = (await api.Inventory(token)).SingleOrDefault(r => r.Id == id);
        if (row == null ? expected != null : expected == null || !Changes.Same(row, expected)
            || !Changes.Same(row, await api.Read(id, token))) throw new ConfigurationError(Changed);
        state.Deployments.Remove(id);
        state.Save(settings);
        return "Management and absence history cleared locally. Review the current route before fresh adoption.";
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
            return "Read-back matches the approved plan. Management confirmed.";
        }
        else
        {
            await api.Inventory(token);
            state.Deployments.Remove(id);
        }
        state.Pending.Remove(id);
        state.Save(settings);
        return "Cleared locally. No LiteLLM changes. Adopt again to manage a surviving deployment.";
    }
}
