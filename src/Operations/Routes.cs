using System.Text.Json;

namespace Litectl;

internal enum SyncStatus { Included, Excluded, Unsupported, Paused, Review }

internal sealed record Binding(Deployment Row, ProviderDefinition? Provider, SyncStatus Status, string Reason, SyncRecord? History = null)
{
    public bool Included => Status == SyncStatus.Included;
    public bool CanToggle => Status is SyncStatus.Included or SyncStatus.Excluded;
    public string Lookup(CatalogSnapshot catalog)
    {
        var model = Row.Model;
        if (Provider == null || catalog.ObservedIds.Contains(model) || catalog.PublishedAlias(model) != null) return model;
        string prefix = Provider.LiteLlm.Adapter + "/";
        return model.StartsWith(prefix, StringComparison.Ordinal) ? model[prefix.Length..] : model;
    }
}

internal sealed class Routes(ProviderFiles files, State state)
{
    private static string? Base(string? url) => url == null ? null :
        ProviderManifest.IsHttpUrl(url) ? new Uri(url).AbsoluteUri.TrimEnd('/') : "invalid";

    public static string Fingerprint(Deployment row) => Disk.Hash(JsonSerializer.Serialize(new
    {
        row.Model, row.Credential, row.Adapter, ApiBase = Base(row.ApiBase)
    }));

    public static Deployment[] Siblings(IEnumerable<Deployment> inventory, Deployment row)
    {
        string? team = Deployment.Text(row.Info, "team_id");
        string? publicName = Deployment.Text(row.Info, "team_public_model_name");
        return inventory.Where(other => other.Id != row.Id &&
            (other.Alias.Equals(row.Alias, StringComparison.OrdinalIgnoreCase) ||
             team != null && team == Deployment.Text(other.Info, "team_id") && publicName != null
                && publicName.Equals(Deployment.Text(other.Info, "team_public_model_name"), StringComparison.OrdinalIgnoreCase))).ToArray();
    }

    // Interrupted beta 1 writes stored a smaller fingerprint. Use it only for those journals.
    public static string LegacySibling(Deployment row) =>
        Disk.Hash(JsonSerializer.Serialize(new { row.Alias, row.Blocked, row.CanWrite, Route = Fingerprint(row) }));

    public static string Sibling(Deployment row) =>
        Disk.Hash(JsonSerializer.Serialize(new
        {
            row.Alias, row.Blocked, row.CanWrite, row.CanRemove, Route = Fingerprint(row),
            Team = Deployment.Text(row.Info, "team_id"), TeamAlias = Deployment.Text(row.Info, "team_public_model_name")
        }));

    public static bool Matches(Deployment row, ProviderDefinition provider, string route) =>
        row.Model == route || row.Model == provider.LiteLlm.Adapter + "/" + route;

    public Binding Bind(Deployment row) => Bind(row, false);
    public Binding BindForPause(Deployment row) => Bind(row, true);

    private Binding Bind(Deployment row, bool ignorePause)
    {
        state.Deployments.TryGetValue(row.Id, out var history);
        Binding Skip(string why, ProviderDefinition? provider = null, SyncStatus status = SyncStatus.Unsupported) =>
            new(row, provider, status, why, history);
        if (state.Pending.ContainsKey(row.Id)) return Skip("A previous write needs review.", status: SyncStatus.Review);
        if (history?.Review != null) return Skip(history.Review, status: SyncStatus.Review);
        if (!row.CanWrite) return Skip("Only global database deployments support sync.");
        if (history != null && history.Fingerprint != Fingerprint(row))
            return Skip("Route or credential changed. Review before syncing.", status: SyncStatus.Review);
        if (row.ApiBase != null && Base(row.ApiBase) == "invalid") return Skip("Unsupported API base.");
        if (row.Credential != null && !NamedCredential.Valid(row.Credential)) return Skip("Unsupported credential name.");

        var providers = files.Providers.Values.Select(p => p.Definition).ToArray();
        var candidates = providers.ToHashSet();
        bool evidence = false;
        void Narrow(IEnumerable<ProviderDefinition> matches)
        {
            candidates.IntersectWith(matches);
            evidence = true;
        }
        if (history != null)
        {
            if (!files.Providers.ContainsKey(history.Provider))
                return Skip("Provider definition unavailable.", status: SyncStatus.Paused);
            Narrow(providers.Where(p => p.Id == history.Provider));
        }
        if (row.Provider != null) Narrow(providers.Where(p => p.Id == row.Provider));
        if (row.Credential != null)
        {
            var named = providers.Where(p => state.For(p).All().Contains(row.Credential)).ToArray();
            if (named.Length > 0) Narrow(named);
        }

        bool Adapter(ProviderDefinition p) => row.Adapter != null ? row.Adapter == p.LiteLlm.Adapter
            : row.Model.StartsWith(p.LiteLlm.Adapter + "/", StringComparison.Ordinal);
        if (row.ApiBase != null)
            Narrow(providers.Where(p => Base(p.LiteLlm.ApiBase) == Base(row.ApiBase) && Adapter(p)));
        else if (evidence)
            Narrow(providers.Where(Adapter));
        else
        {
            // A native adapter can be explicit on a bare route or embedded in a prefixed one.
            // Generic OpenAI-compatible adapters always need other evidence.
            Narrow(providers.Where(p => Adapter(p) && p.LiteLlm.Adapter is not ("custom_openai" or "openai")
                && (p.Id == p.LiteLlm.Adapter || (p.Id, p.LiteLlm.Adapter) == ("aimlapi", "aiml")
                    || p.LiteLlm.ModelTemplate == p.LiteLlm.Adapter + "/{modelId}")));
        }
        if (candidates.Count != 1)
            return Skip("Unknown, conflicting or ambiguous routing evidence.");

        var provider = candidates.Single();
        if (!provider.Enabled || !ignorePause && !provider.Sync.Enabled) return Skip("Provider sync disabled.", provider, SyncStatus.Paused);
        if (!ignorePause && state.For(provider).Disconnected) return Skip("Provider paused.", provider, SyncStatus.Paused);
        if (state.Exclusions.TryGetValue(row.Id, out var excluded))
        {
            string reason = excluded.Fingerprint == Fingerprint(row) ? "Excluded locally. No automatic changes."
                : "Route changed since exclusion. Check this route before including it.";
            return Skip(reason, provider, SyncStatus.Excluded);
        }
        if (history != null && !Matches(row, provider, history.Route))
            return Skip("Route or adapter changed.", provider, SyncStatus.Review);
        return new(row, provider, SyncStatus.Included, "Supported provider. Sync applies known metadata.", history);
    }

    public Binding[] Equivalents(IEnumerable<Deployment> rows, Offering offer, CatalogSnapshot catalog)
    {
        var matches = new List<Binding>();
        foreach (var row in rows)
        {
            var bound = Bind(row);
            if (bound.Provider?.Id != offer.Provider.Id)
            {
                if (bound.Provider != null || row.Provider != offer.Provider.Id
                    && row.Credential != state.For(offer.Provider).Primary
                    && Base(row.ApiBase) != Base(offer.Provider.LiteLlm.ApiBase)) continue;
                bound = bound with { Provider = offer.Provider };
            }
            var route = bound.Lookup(catalog);
            if (route == offer.Route || !offer.Synthetic && catalog.PublishedAlias(route)?.Id == offer.Route)
                matches.Add(bound);
        }
        return [.. matches];
    }

    public static Deployment NewRow(Offering offer, string credential, string id)
    {
        var p = offer.Provider;
        var parameters = new Dictionary<string, object>
        {
            ["model"] = p.Route(offer.Route),
            ["api_base"] = p.LiteLlm.ApiBase,
            ["litellm_credential_name"] = credential
        };
        if (p.LiteLlm.ModelTemplate == "{modelId}") parameters["custom_llm_provider"] = p.LiteLlm.Adapter;
        return new(id, offer.Alias, p.Route(offer.Route), JsonSerializer.SerializeToElement(parameters),
            JsonSerializer.SerializeToElement(new { id, db_model = true, blocked = false }));
    }
}
