namespace Litectl;

internal sealed record PathPreview(Plan[] Eligible, string[] Conflicts, string[] Skipped, int Unchanged);

internal sealed partial class Manager
{
    public async Task<PathPreview> PreviewPaths(bool includeLab, CancellationToken token)
    {
        settings.CheckCurrent();
        var state = State.Load(settings);
        var files = Definitions(settings);
        var routes = new Routes(files, state);
        progress?.Invoke(new("Reading LiteLLM inventory"));
        var rows = await api.Inventory(token);
        var taken = rows.Select(r => r.Alias).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var pending in state.Pending.Values)
            if (pending.Alias != null) taken.Add(pending.Alias);

        List<Plan> candidates = [];
        List<string> skipped = [];
        int unchanged = 0, reviewed = 0;
        foreach (var row in rows.OrderBy(r => r.Alias, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            progress?.Invoke(new("Checking model paths", row.Alias, reviewed, rows.Count));
            reviewed++;
            var binding = routes.Bind(row);
            if (!binding.Included) { skipped.Add($"{row.Alias} · {binding.Status}"); continue; }
            if (binding.History is not { Name: { } name } history)
            {
                skipped.Add($"{row.Alias} · Sync or review the name first");
                continue;
            }
            if (name.Id.StartsWith("dynamic/", StringComparison.Ordinal)) { unchanged++; continue; }
            string provider = history.Provider;
            var decision = state.Decisions.GetValueOrDefault(Registry.Key(provider, history.Route));
            var mapped = decision?.KeepLab == true ? name : name with { Id = state.MapLab(name.Id) };
            string target = mapped.Alias(provider, includeLab);
            if (row.Alias == target) { unchanged++; continue; }
            // Never infer an identity by splitting a user-defined alias.
            if (row.Alias != name.Alias(provider, !includeLab) && row.Alias != mapped.Alias(provider, !includeLab))
            {
                skipped.Add($"{row.Alias} · Custom path");
                continue;
            }
            candidates.Add(new(new(ActionKind.Path, row.Id, provider), row, null, target, Changes.None,
                Routes.Siblings(rows, row), Disk.Hash(Enabled(files, provider).Unresolved)));
        }

        List<Plan> eligible = [];
        List<string> conflicts = [];
        foreach (var group in candidates.GroupBy(p => p.Alias, StringComparer.OrdinalIgnoreCase))
            if (taken.Contains(group.Key) || group.Count() > 1)
                conflicts.AddRange(group.Select(p => $"{p.Row.Alias} → {p.Alias}"));
            else eligible.Add(group.Single());
        return new([.. eligible], [.. conflicts], [.. skipped], unchanged);
    }

    public async Task<Outcome[]> CommitPaths(bool includeLab, Plan[] approved, CancellationToken token)
    {
        using var file = await Disk.Acquire(settings.Data, token);
        var fresh = (await PreviewPaths(includeLab, token)).Eligible.ToDictionary(p => p.Id);
        if (approved.Length == 0 || approved.Select(p => p.Id).Distinct().Count() != approved.Length ||
            approved.Any(p => !fresh.TryGetValue(p.Id, out var current) || !p.Same(current)))
            throw new ConfigurationError(Changed);

        var state = State.Load(settings);
        List<Outcome> results = [];
        foreach (var plan in approved)
        {
            token.ThrowIfCancellationRequested();
            progress?.Invoke(new("Updating model paths", plan.Alias, results.Count, approved.Length));
            try
            {
                await Write(state, fresh[plan.Id], token);
                results.Add(new(plan.Id, plan.Provider, true, "Path verified", Alias: plan.Alias));
            }
            catch (Exception e) when (e is ConfigurationError or ApiError)
            {
                results.Add(new(plan.Id, plan.Provider, false, Problems.Describe(e), Alias: plan.Row.Alias));
            }
        }
        if (settings.IncludeLab != includeLab && results.All(r => r.Success))
        {
            settings.CheckCurrent();
            settings.With("naming.include_lab", includeLab).Save();
        }
        return [.. results];
    }
}
