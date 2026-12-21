using System.Text.Json;

namespace Litectl;

internal enum Ownership { External, Unmanaged, Managed }

internal sealed record Binding(Deployment Row, ProviderDefinition? Provider, Ownership Ownership, string Reason, Managed? Owner = null)
{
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

    public static string Sibling(Deployment row) =>
        Disk.Hash(JsonSerializer.Serialize(new { row.Alias, row.Blocked, row.CanWrite, Route = Fingerprint(row) }));

    public static bool Matches(Deployment row, ProviderDefinition provider, string route) =>
        row.Model == route || row.Model == provider.LiteLlm.Adapter + "/" + route;

    public Binding Bind(Deployment row)
    {
        state.Deployments.TryGetValue(row.Id, out var owner);
        Binding External(string why, ProviderDefinition? provider = null) => new(row, provider, Ownership.External, why, owner);
        if (owner?.Review != null) return External(owner.Review);
        if (!row.CanWrite) return External("Only global database deployments are supported.");
        if (owner != null && owner.Fingerprint != Fingerprint(row)) return External("Routing identity changed. Review ownership.");
        if (row.ApiBase != null && Base(row.ApiBase) == "invalid") return External("Unsupported API base.");
        if (row.Credential != null && !NamedCredential.Valid(row.Credential)) return External("Unsupported credential name.");

        var providers = files.Providers.Values.Select(p => p.Definition).ToArray();
        var candidates = providers.ToHashSet();
        bool evidence = false;
        void Narrow(IEnumerable<ProviderDefinition> matches)
        {
            candidates.IntersectWith(matches);
            evidence = true;
        }
        if (owner != null) Narrow(providers.Where(p => p.Id == owner.Provider));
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
        else if (row.Credential == null)
            Narrow(providers.Where(p => p.Id == p.LiteLlm.Adapter && Adapter(p)
                && row.Model.StartsWith(p.LiteLlm.Adapter + "/", StringComparison.Ordinal)));
        if (!evidence || candidates.Count != 1)
            return External("Unknown, conflicting or ambiguous routing evidence.");

        var provider = candidates.Single();
        if (!provider.Enabled) return External("Provider disabled.", provider);
        if (state.Pending.ContainsKey(row.Id)) return External("A previous operation needs review.", provider);
        if (state.For(provider).Disconnected) return External("Provider disconnected.", provider);
        if (owner == null) return new(row, provider, Ownership.Unmanaged, "Recognized. Adoption required.");
        if (!Matches(row, provider, owner.Route)) return External("Route or adapter changed.", provider);
        return new(row, provider, Ownership.Managed, "Verified local ownership.", owner);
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
