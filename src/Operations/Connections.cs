namespace Litectl;

internal enum ConnectionAction { Associate, Create, Replace, Disconnect, Inspect }

internal sealed record ConnectionPlan(ConnectionAction Action, string Provider, string Name, string Scope,
    NamedCredential Lookup, Association Previous, Deployment[] Affected, string[] SyncTargets)
{
    public bool Same(ConnectionPlan next) => Action == next.Action && Name == next.Name && Provider == next.Provider
        && Scope == next.Scope && Lookup == next.Lookup && SyncTargets.SequenceEqual(next.SyncTargets)
        && Previous.Primary == next.Previous.Primary && Previous.Disconnected == next.Previous.Disconnected
        && Previous.Alternatives.SequenceEqual(next.Previous.Alternatives)
        && Affected.Length == next.Affected.Length && Affected.All(row => next.Affected.Any(r => Changes.Same(row, r)));

    public string DeletionGate => Affected.Length != 0 ? "Credential in use. Remove all dependencies before considering deletion."
        : "Deletion unavailable. LiteLLM's key-scoped inventory cannot prove complete dependency coverage.";
}

internal sealed partial class Manager
{
    public async Task<ConnectionPlan> Connection(string provider, string name, ConnectionAction action, CancellationToken token)
    {
        settings.CheckCurrent();
        var state = State.Load(settings);
        var files = Definitions(settings);
        var manifest = Enabled(files, provider);
        var current = state.For(manifest.Definition);
        if (!NamedCredential.Valid(name)) throw new ConfigurationError("Enter a valid LiteLLM credential name.");
        if (action != ConnectionAction.Inspect && state.Pending.Values.Any(p => p.Credential == name
            || action == ConnectionAction.Disconnect && p.Provider == provider))
            throw new ConfigurationError("Review pending operations for this credential first.");

        var credential = action == ConnectionAction.Disconnect ? new NamedCredential(name, Access.Untested)
            : await api.Lookup(name, token);
        if (action is ConnectionAction.Create or ConnectionAction.Associate or ConnectionAction.Replace)
        {
            var discovered = await api.Discover([name], token);
            var expected = action == ConnectionAction.Create ? Access.Missing : Access.Verified;
            if (credential.Status != expected || discovered.Status(name) != expected)
                throw new ConfigurationError($"Credential name {credential.Status}. Verify permissions or choose another name.");
            if (action == ConnectionAction.Replace && discovered.Names[name].Source is { } source && source != "db")
                throw new ConfigurationError("Only database credentials can be updated.");
        }
        var rows = await api.Inventory(token);
        var routes = new Routes(files, state);
        var targets = action == ConnectionAction.Disconnect
            ? rows.Select(routes.Bind).Where(b => b.Included && b.Provider?.Id == provider).Select(b => b.Row.Id)
                .Union(state.Deployments.Where(p => p.Value.Provider == provider).Select(p => p.Key)).Order().ToArray()
            : [];
        var affected = rows.Where(r => action == ConnectionAction.Disconnect ? targets.Contains(r.Id) : r.Credential == name).ToArray();
        return new(action, provider, name, Disk.Hash(manifest.Unresolved), credential, current, affected, targets);
    }

    public async Task<Outcome[]> Connect(ConnectionPlan plan, string? secret, CancellationToken token)
    {
        if (plan.Action == ConnectionAction.Inspect) throw new ConfigurationError(plan.DeletionGate);
        using var file = await Disk.Acquire(settings.Data, token);
        var state = State.Load(settings);
        var current = await Connection(plan.Provider, plan.Name, plan.Action, token);
        if (!plan.Same(current)) throw new ConfigurationError(Changed);
        var files = Definitions(settings);
        var manifest = Enabled(files, plan.Provider);
        var definition = manifest.Definition;
        if (Disk.Hash(manifest.Unresolved) != plan.Scope) throw new ConfigurationError(Changed);
        if (plan.Action == ConnectionAction.Disconnect)
        {
            var routes = new Routes(files, state);
            List<Outcome> outcomes = [];
            foreach (string id in plan.SyncTargets)
            {
                try
                {
                    var expected = plan.Affected.SingleOrDefault(r => r.Id == id)
                        ?? throw new ConfigurationError("Deployment is outside inventory visibility.");
                    var live = await api.Read(id, token);
                    if (!Changes.Same(expected, live) || routes.Bind(live) is not { Included: true })
                        throw new ConfigurationError(Changed);
                    outcomes.Add(new(id, plan.Provider, true, "Route verified. No LiteLLM changes."));
                }
                catch (Exception e) when (e is ApiError or ConfigurationError)
                {
                    outcomes.Add(new(id, plan.Provider, false, Problems.Describe(e)));
                }
            }
            bool complete = outcomes.All(x => x.Success);
            if (complete)
            {
                foreach (var id in plan.SyncTargets)
                    if (state.Deployments.TryGetValue(id, out var history))
                        state.Deployments[id] = history with { Presence = null, Status = "Provider disconnected" };
                state.Associations[plan.Provider] = plan.Previous with { Disconnected = true };
                state.Save(settings);
            }
            outcomes.Add(new(plan.Name, plan.Provider, complete, complete ? "Disconnected. Credential retained." : "Disconnect incomplete."));
            return [.. outcomes];
        }

        if (plan.Action is ConnectionAction.Create or ConnectionAction.Replace)
        {
            bool replace = plan.Action == ConnectionAction.Replace;
            if (string.IsNullOrWhiteSpace(secret)) throw new ConfigurationError("Enter a provider API key.");
            string key = "credential:" + plan.Name;
            if (state.Pending.ContainsKey(key)) throw new ConfigurationError("Review the pending credential change.");
            var action = replace ? ActionKind.UpdateKey : ActionKind.CreateKey;
            state.Pending.Add(key, new(action, plan.Name, plan.Provider, plan.Name, DateTimeOffset.UtcNow));
            state.Save(settings);
            try { await api.SaveCredential(plan.Name, definition.LiteLlm.Adapter, secret, replace, token); }
            catch (Exception e) when (e is ConfigurationError or ApiError { MayHaveCommitted: false })
            {
                state.Pending.Remove(key);
                state.Save(settings);
                throw;
            }
            await api.VerifyCredential(plan.Name, token);
            state.Pending.Remove(key);
        }
        if (plan.Action != ConnectionAction.Replace)
            state.Associations[plan.Provider] = plan.Previous.Select(plan.Name);
        state.Save(settings);
        return [new(plan.Name, plan.Provider, true, plan.Action == ConnectionAction.Associate
            ? "Connected by verified name. Supported deployments will sync unless excluded."
            : "Write acknowledged. Name verified. Secret and inference untested.")];
    }
}
