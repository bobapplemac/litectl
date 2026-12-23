namespace Litectl;

internal sealed record PauseStep(string Id, string Alias, bool Change, string Description, string Siblings);

internal sealed partial class Manager
{
    private static PauseStep[] PauseSteps(string provider, ConnectionAction action, ProviderFiles files,
        State state, IReadOnlyList<Deployment> rows)
    {
        var routes = new Routes(files, state);
        var steps = new List<PauseStep>();
        bool pause = action == ConnectionAction.Pause;
        foreach (var row in rows.OrderBy(r => r.Id))
        {
            var binding = routes.BindForPause(row);
            var owned = state.ProviderBlocks.GetValueOrDefault(row.Id);
            if (binding.Provider?.Id != provider && owned?.Provider != provider) continue;
            if (!binding.CanToggle || binding.Provider?.Id != provider || row.Blocked == null ||
                owned != null && (owned.Provider != provider || owned.Fingerprint != Routes.Fingerprint(row)))
            {
                if (pause) throw new ConfigurationError($"Cannot safely verify {row.Alias}. Review this deployment before continuing.");
                steps.Add(new(row.Id, row.Alias, false, "Skip changed route · release pause record", ""));
                continue;
            }
            bool change = pause ? row.Blocked == false : owned != null && row.Blocked == true;
            string label = change ? pause ? "Disable" : "Enable" : row.Blocked == true ? "Keep disabled" : "Keep enabled";
            if (!binding.Included) label += " · excluded from sync";
            string siblings = string.Join(",", Routes.Siblings(rows, row).OrderBy(r => r.Id).Select(Routes.Sibling));
            steps.Add(new(row.Id, row.Alias, change, label, siblings));
        }
        var known = state.Deployments.Where(p => p.Value.Provider == provider).Select(p => p.Key)
            .Union(state.ProviderBlocks.Where(p => p.Value.Provider == provider).Select(p => p.Key));
        foreach (var id in known.Except(steps.Select(s => s.Id)).Order().ToArray())
        {
            if (pause) throw new ConfigurationError("A known deployment is missing or changed. Review inventory and pending actions first.");
            steps.Add(new(id, "", false, "Skip unavailable route · release pause record", ""));
        }
        return [.. steps];
    }

    private async Task<Outcome[]> ApplyPause(ConnectionPlan plan, State state, CancellationToken token)
    {
        bool pause = plan.Action == ConnectionAction.Pause;
        var provider = plan.Provider;
        var rows = await api.Inventory(token);
        var inventory = rows.ToDictionary(r => r.Id);
        if (!plan.Steps.SequenceEqual(PauseSteps(provider, plan.Action, Definitions(settings), state, rows))
            || plan.Affected.Any(r => !inventory.TryGetValue(r.Id, out var current) || !Changes.Same(r, current)))
            throw new ConfigurationError(Changed);

        // Persist the sync pause first. Interruption leaves a resumable operation and no automatic enables.
        if (pause)
        {
            state.Associations[provider] = plan.Previous with { Disconnected = true };
            foreach (var (id, history) in state.Deployments.Where(p => p.Value.Provider == provider).ToArray())
                state.Deployments[id] = history with { Presence = null };
            state.Save(settings);
        }
        var results = new List<Outcome>();
        var changes = plan.Steps.Where(s => s.Change).ToArray();
        foreach (var step in changes)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                progress?.Invoke(new(pause ? "Disabling models" : "Restoring models", step.Alias, results.Count, changes.Length));
                var row = plan.Affected.Single(r => r.Id == step.Id);
                var kind = pause ? ActionKind.PauseModel : ActionKind.ResumeModel;
                var change = new Plan(new(kind, row.Id, provider), row, null, row.Alias, Changes.None,
                    Routes.Siblings(inventory.Values, row), plan.Scope);
                await Write(state, change, token);
                // Subsequent writes to the same alias must check the updated sibling.
                if (change.Siblings.Length > 0) inventory[row.Id] = await api.Read(row.Id, token);
                results.Add(new(row.Id, provider, true, pause ? "Disabled" : "Enabled", Alias: row.Alias));
            }
            catch (Exception e) when (e is ApiError or ConfigurationError)
            {
                results.Add(new(step.Id, provider, false, Problems.Describe(e), Alias: step.Alias));
                foreach (var skipped in plan.Steps.SkipWhile(s => s.Id != step.Id).Skip(1).Where(s => s.Change))
                    results.Add(new(skipped.Id, provider, false, "Not attempted", Alias: skipped.Alias));
                break;
            }
        }
        bool complete = results.All(r => r.Success);
        if (complete)
        {
            var after = await api.Inventory(token);
            var latest = PauseSteps(provider, plan.Action, Definitions(settings), state, after);
            if (!latest.Select(s => s.Id).SequenceEqual(plan.Steps.Select(s => s.Id)) || latest.Any(s => s.Change)
                || plan.Steps.Where(s => s.Change).Any(step => !after.Any(row => row.Id == step.Id &&
                    row.Blocked == pause && Routes.Fingerprint(row) == Routes.Fingerprint(inventory[step.Id]))))
                throw new ConfigurationError("Deployment status changed. Sync stays paused. Check the provider before retrying.");
        }
        if (!pause && complete)
        {
            foreach (var step in plan.Steps) state.ProviderBlocks.Remove(step.Id);
            state.Associations[provider] = plan.Previous with { Disconnected = false };
            state.Save(settings);
        }
        results.Add(new(plan.Name, provider, complete, complete
            ? $"{(pause ? "Paused" : "Resumed")} · {results.Count} models changed"
            : "Partial change. Sync stays paused. Check pending actions and review the provider again."));
        return [.. results];
    }
}
