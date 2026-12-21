namespace Litectl;

internal sealed record Availability(Managed Owner, string Message, bool ShouldBlock);

internal sealed record CatalogRead(Manifest Manifest, string Scope, CatalogSnapshot Catalog, string? Inconclusive)
{
    public static CatalogRead Evaluate(Manifest manifest, string scope, CatalogSnapshot catalog, State state)
    {
        int count = catalog.ObservedIds.Count;
        state.Baselines.TryGetValue(scope, out var last);
        int previous = last?.Count ?? 0;
        string? warning = manifest.Definition.Catalog.Completeness == null ? "Provider completeness is unverified"
            : !catalog.HasCompleteEnvelope || count == 0 ? "Incomplete or cached catalog"
            : previous - count > Math.Max(1, previous / 10) ? "Unexpected catalog contraction"
            : null;
        if (warning == null) state.Baselines[scope] = new(count, DateTimeOffset.UtcNow);
        return new(manifest, scope, catalog, warning);
    }

    public Availability Check(Managed owner, Deployment row, Settings settings)
    {
        var provider = Manifest.Definition;
        bool enabled = provider.Sync.AutoDisableMissingModels ?? settings.AutoDisable;
        int threshold = provider.Sync.MissingModelConfirmations ?? settings.Threshold;
        string route = owner.Route;
        if (!enabled || owner.Presence?.Scope != Scope || owner.AutoBlocked && row.Blocked == false)
            owner = owner with { Presence = null };
        if (row.Blocked == false) owner = owner with { AutoBlocked = false };

        if (Catalog.ObservedIds.Contains(route))
        {
            bool eligible = Catalog.Exact(route) != null;
            bool returned = owner.Presence?.Absences > 0 || owner.AutoBlocked && owner.Status == "Disabled after confirmed absences";
            var observed = enabled && eligible && Inconclusive == null ? new Presence(Scope, 0, DateTimeOffset.UtcNow)
                : owner.Presence is { } p ? p with { Absences = 0 } : null;
            string result = !eligible ? "Present but ineligible" : returned ? "Returned" : "Present";
            if (row.Blocked == true) result += " · blocked, enable manually";
            return new(owner with { Presence = observed }, result, false);
        }
        if (Catalog.PublishedAlias(route) != null)
            return new(owner, "Published alias only · absence unproven", false);
        if (provider.Variants?.Any(v => v.Selectable && route.EndsWith(v.Suffix, StringComparison.Ordinal)
            && Catalog.ObservedIds.Contains(route[..^v.Suffix.Length])) == true)
            return new(owner, "Selectable route · no independent absence evidence", false);
        if (!enabled) return new(owner, "Missing · automatic disabling off", false);
        if (Inconclusive != null) return new(owner, "Missing · " + Inconclusive, false);
        if (owner.Presence == null) return new(owner, "Missing · no prior confirmed exact presence", false);
        if (row.Blocked == true) return new(owner, "Missing · already blocked", false);
        if (row.Blocked == null) return new(owner, "Missing · block status unknown", false);

        int count = Math.Min(threshold, owner.Presence.Absences + 1);
        owner = owner with { Presence = owner.Presence with { Absences = count } };
        return new(owner, $"Missing {count}/{threshold}", count >= threshold);
    }
}
