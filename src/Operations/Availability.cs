namespace Litectl;

internal sealed record Availability(SyncRecord History, string Message, bool ShouldBlock, bool ShouldRemove = false,
    ActionKind? OutageAction = null)
{
    public bool ChangesBlock => ShouldBlock || OutageAction == ActionKind.OutageRecover;
}

internal sealed record CatalogRead(Manifest Manifest, string Scope, CatalogSnapshot Catalog, string? Inconclusive)
{
    public static CatalogRead Evaluate(Manifest manifest, string scope, CatalogSnapshot catalog, State state)
    {
        int count = catalog.ObservedIds.Count;
        state.Baselines.TryGetValue(scope, out var last);
        int previous = last?.Count ?? 0;
        string? warning = !manifest.Definition.Catalog.TracksAbsences ? "Provider completeness is unverified"
            : !catalog.FreshResponse || !catalog.HasCompleteEnvelope || count == 0 ? "Incomplete or cached catalog"
            : previous - count > Math.Max(1, previous / 10) ? "Unexpected catalog contraction"
            : null;
        if (warning == null) state.Baselines[scope] = new(count, DateTimeOffset.UtcNow);
        return new(manifest, scope, catalog, warning);
    }

    public Availability Check(SyncRecord history, Deployment row, Settings settings, CatalogModel? details = null)
    {
        var provider = Manifest.Definition;
        bool enabled = provider.Sync.AutoDisableMissingModels ?? settings.AutoDisable;
        int threshold = provider.Sync.MissingModelConfirmations ?? settings.Threshold;
        string route = history.Route;
        if (!enabled || history.Presence?.Scope != Scope || history.AutoBlocked && row.Blocked == false)
            history = history with { Presence = null };
        if (row.Blocked == false) history = history with { AutoBlocked = false, OutageBlockedAt = null, MissingScope = null };

        if (Catalog.ObservedIds.Contains(route))
        {
            var model = Catalog.Exact(route);
            bool eligible = model != null;
            bool retired = CatalogModel.Past(model?.Retirement);
            bool expired = provider.Diagnostics?.ExpiryPath == "$.expiration_date" && CatalogModel.Past(model?.Expiry);
            if (retired || expired || model is { FreeRoute: true, Expired: true })
            {
                bool fresh = Catalog.FreshResponse && (!provider.Catalog.TracksAbsences || Inconclusive == null);
                if (fresh) history = history with { OutageBlockedAt = null, MissingScope = null };
                if (retired && fresh && settings.AutoRemoveRetired && row.CanWrite)
                    return new(history, $"Explicit retirement {model!.Retirement}", false, true);
                string reason = retired ? "Route retired" : expired ? "Route expired" : "Free route expired";
                string? skip = row.Blocked == true ? "already disabled" : !enabled ? "automatic disabling off"
                    : !fresh ? "unverified response"
                    : row.Blocked == null ? "block status unknown" : null;
                return new(history with { Presence = null }, skip == null ? reason : $"{reason} · {skip}", skip == null);
            }
            bool recover = enabled && history.OutageBlockedAt != null && row.Blocked == true
                && model is { Expired: false } && Inconclusive == null
                && (history.MissingScope == null || history.MissingScope == Scope);
            if (provider.Diagnostics?.EndpointPricing == "openuncensored")
            {
                bool confirmed = Inconclusive == null && model != null && details?.Id == route
                    && details.BackendAvailable != null && details.BackendAvailable == model.BackendAvailable;
                if (confirmed && model!.BackendAvailable == false)
                {
                    string? skip = row.Blocked == true ? "already disabled" : !enabled ? "automatic disabling off"
                        : row.Blocked == null ? "block status unknown" : null;
                    const string reason = "All configured backends offline";
                    return new(history with { Presence = null }, skip == null ? reason : $"{reason} · {skip}", skip == null,
                        OutageAction: skip == null ? ActionKind.OutageDisable : null);
                }
                recover &= confirmed && model!.BackendAvailable == true;
                if (!confirmed && (model?.BackendAvailable == false || history.AutoBlocked))
                    return new(history, "Backend availability unverified", false);
            }
            bool returned = history.Presence?.Absences > 0 || history.AutoBlocked;
            var observed = enabled && eligible && Inconclusive == null ? new Presence(Scope, 0, DateTimeOffset.UtcNow)
                : history.Presence is { } p ? p with { Absences = 0 } : null;
            if (recover && (history.MissingScope != null || provider.Diagnostics?.EndpointPricing == "openuncensored"))
                return new(history with { Presence = observed }, history.MissingScope != null ? "Returned to catalog" : "Backend online",
                    false, OutageAction: ActionKind.OutageRecover);
            if (history.MissingScope != null && row.Blocked == true && Inconclusive != null)
                return new(history, "Recovery deferred · " + Inconclusive, false);
            string result = !eligible ? "Present but ineligible" : returned ? "Returned" : "Present";
            if (row.Blocked == true) result += " · blocked, enable manually";
            return new(history with { Presence = observed }, result, false);
        }
        if (Catalog.PublishedAlias(route) != null)
            return new(history, "Published alias only · absence unproven", false);
        if (provider.Variants?.Any(v => v.Selectable && route.EndsWith(v.Suffix, StringComparison.Ordinal)
            && Catalog.ObservedIds.Contains(route[..^v.Suffix.Length])) == true)
            return new(history, "Selectable route · no independent absence evidence", false);
        if (!enabled) return new(history, "Missing · automatic disabling off", false);
        if (Inconclusive != null) return new(history, "Missing · " + Inconclusive, false);
        if (history.Presence == null) return new(history, "Missing · no prior confirmed exact presence", false);
        if (row.Blocked == true) return new(history, "Missing · already blocked", false);
        if (row.Blocked == null) return new(history, "Missing · block status unknown", false);

        int count = Math.Min(threshold, history.Presence.Absences + 1);
        history = history with { Presence = history.Presence with { Absences = count } };
        return new(history, $"Missing {count}/{threshold}", count >= threshold,
            OutageAction: count >= threshold ? ActionKind.CatalogDisable : null);
    }
}
