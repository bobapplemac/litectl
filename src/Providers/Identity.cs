using System.Text.Json;
using System.Text.RegularExpressions;

namespace Litectl;

internal sealed record Canonical(string Id, string Title, string[] Repositories);
internal sealed record Registry(Canonical[] Models, Dictionary<string, string> Routes)
{
    public static readonly Registry Empty = new([], []);
    public static string Key(string provider, string route) => provider + "/" + route;

    public static Registry Parse(JsonElement root)
    {
        var models = new List<Canonical>();
        var routes = new Dictionary<string, string>(StringComparer.Ordinal);
        var list = Deployment.Value(root, "models");
        var providers = Deployment.Value(root, "providers");
        if (list.ValueKind != JsonValueKind.Object || providers.ValueKind != JsonValueKind.Object)
            throw new ConfigurationError("Unexpected models.dev catalog format.");
        foreach (var item in list.EnumerateObject())
        {
            string id = item.Name.ToLowerInvariant();
            var title = Deployment.Text(item.Value, "name");
            if (!ModelName.Valid(id, title)) continue;
            var weights = Deployment.Value(item.Value, "weights");
            string[] repos = weights.ValueKind == JsonValueKind.Array
                ? weights.EnumerateArray().Select(w => Catalog.Repository(Deployment.Text(w, "url"))).OfType<string>().ToArray()
                : [];
            models.Add(new(id, title!, repos));
        }
        if (models.Count == 0) throw new ConfigurationError("No usable canonical models.");
        foreach (var entry in providers.EnumerateObject())
        {
            var items = Deployment.Value(entry.Value, "models");
            if (items.ValueKind != JsonValueKind.Object || !ProviderManifest.IsId(entry.Name)) continue;
            foreach (var item in items.EnumerateObject())
            {
                var id = Deployment.Text(item.Value, "canonical_model_id")?.ToLowerInvariant();
                if (id != null && Deployment.ValidIdentity(item.Name)) routes[Key(entry.Name, item.Name)] = id;
            }
        }
        return new(models.ToArray(), routes);
    }
}

internal sealed record ModelName(string Id, string Title, bool Provisional = false)
{
    public string Alias(string provider, bool includeLab) =>
        Registry.Key(provider, includeLab ? Id : Id[(Id.IndexOf('/') + 1)..]);

    public static bool Valid(string? id, string? title) =>
        id is { Length: <= 256 } && Regex.IsMatch(id, @"^[a-z0-9~][a-z0-9_.~-]*/[a-z0-9][a-z0-9_.:+-]*\z")
        && title is { Length: <= 256 } && Deployment.ValidIdentity(title);
}

internal sealed record Offering(ProviderDefinition Provider, CatalogModel Model, string Route, ModelName Name,
    string Group, string Evidence, bool ConfirmIdentity, bool Dynamic, bool Synthetic, string[] Variants, ModelName? Suggested = null)
{
    public string? GroupTitle { get; init; }
    public string CatalogTitle => GroupTitle ?? Name.Title;
    public string? SourceLab { get; init; }
    public string Key => Registry.Key(Provider.Id, Route);
    public bool IncludeLab { get; init; } = true;
    public string Alias => Name.Alias(Provider.Id, IncludeLab || Dynamic);
    public string Lab => Name.Id.Split('/')[0];
    public string Label => Variants.Length == 0 ? "Default" : string.Join(", ", Variants);
}

// Identity resolution is for discovery. It never decides which ID to send to the upstream.
internal sealed class Resolver
{
    private readonly Registry registry;
    private readonly Dictionary<string, Canonical> canonical;
    private readonly ILookup<string, Canonical> names;
    private readonly ILookup<string, Canonical> repositories;
    private readonly ILookup<string, CatalogModel> router;

    public Resolver(Registry registry, CatalogSnapshot? openRouter = null)
    {
        this.registry = registry;
        canonical = registry.Models.GroupBy(m => m.Id).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single());
        names = canonical.Values.SelectMany(m => new[] { (Comparable(m.Title), m), (Comparable(Leaf(m.Id)), m) })
            .ToLookup(pair => pair.Item1, pair => pair.Item2);
        repositories = canonical.Values.SelectMany(m => m.Repositories.Select(r => (r, m))).ToLookup(x => x.r, x => x.m);
        router = (openRouter?.Models ?? []).Where(m => !m.Id.StartsWith('~'))
            .SelectMany(m => m.AlternateIds.Prepend(m.Id).Select(id => (id, m)))
            .ToLookup(x => Comparable(Leaf(x.id)), x => x.m);
    }

    private static string Leaf(string input) => input[(input.LastIndexOf('/') + 1)..];
    private static string Slug(string input) => Regex.Replace(input.Trim().ToLowerInvariant(), @"[\s_-]+", "-");
    private static string Comparable(string input) => Regex.Replace(Slug(input), @"(?<=\d)\.(?=\d)", "-");
    private static string Clean(string input) => Regex.Replace(Slug(input), @"[^a-z0-9_.:+-]", "-").Trim('-', '_', '.', ':', '+');

    public IEnumerable<Offering> List(ProviderDefinition provider, CatalogSnapshot snapshot)
    {
        foreach (var model in snapshot.Models)
        {
            var offer = Resolve(provider, model);
            yield return offer;
            if (offer.Dynamic || offer.Variants.Length != 0 || model.Id.Contains(':')) continue;
            foreach (var variant in provider.Variants ?? [])
            {
                if (!variant.Selectable || snapshot.ObservedIds.Contains(model.Id + variant.Suffix)) continue;
                // Synthetic routing options have no independent source for capabilities, costs or absence.
                yield return offer with
                {
                    Route = model.Id + variant.Suffix,
                    Name = Compose(offer.Name, [variant]), GroupTitle = offer.CatalogTitle,
                    Synthetic = true, Variants = [variant.Label],
                    Evidence = offer.Evidence + " · selectable route without separate metadata"
                };
            }
        }
    }

    public Offering Resolve(ProviderDefinition provider, CatalogModel model)
    {
        string route = model.Id;
        var rules = provider.Variants ?? [];
        var picked = new HashSet<Variant>();
        string core = route;
        while (rules.Where(v => !picked.Contains(v) && core.EndsWith(v.Suffix, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(v => v.Suffix.Length).FirstOrDefault() is { } part)
        {
            picked.Add(part);
            core = core[..^part.Suffix.Length];
        }
        var paths = provider.Identity;
        bool dynamic = paths?.DynamicIds?.Contains(route) == true
            || paths?.DynamicPrefixes?.Any(s => route.StartsWith(s, StringComparison.Ordinal)) == true
            || paths?.DynamicSuffixes?.Any(s => core.EndsWith(s, StringComparison.Ordinal)) == true;
        if (dynamic)
        {
            var label = new ModelName("dynamic/" + Clean(route.Replace('/', '-').Replace("~", "rolling-")), model.Title ?? route);
            return new(provider, model, route, label, provider.Id + "/" + route, "Dynamic route", false, true, false, []);
        }

        var hits = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string? id, string reason)
        {
            if (id != null && canonical.ContainsKey(id)) hits.TryAdd(id, reason);
        }
        void Find(string id)
        {
            Add(registry.Routes.GetValueOrDefault(Registry.Key(provider.Id, id)), "models.dev provider mapping");
            Add(id.ToLowerInvariant(), "canonical ID");
        }
        Find(route);
        if (model.Weights != null)
            foreach (var match in repositories[model.Weights]) Add(match.Id, "Hugging Face weights");
        bool fullMatch = hits.Count > 0;
        if (!fullMatch && picked.Count > 0) Find(core);
        if (!fullMatch && model.BaseModel != null)
            foreach (var match in repositories[model.BaseModel]) Add(match.Id, "base weights");
        var variants = rules.Where(picked.Contains).ToArray();
        var normalized = Comparable(Leaf(core));
        var alternatives = router[normalized].DistinctBy(m => m.Id).ToArray();
        if (hits.Count == 0)
        {
            foreach (var match in names[normalized]) Add(match.Id, "normalized name");
            if (hits.Count == 0 && model.Title != null)
                foreach (var match in names[Comparable(model.Title)]) Add(match.Id, "provider title");
            if (alternatives.Length == 1 && provider.Id != "openrouter")
                Add(registry.Routes.GetValueOrDefault(Registry.Key("openrouter", alternatives[0].Id)), "OpenRouter cross-reference");
        }

        // A repository reference is not permission to drop a published revision.
        var revision = Regex.Match(core, @"-(\d{4}|\d{8}|\d{4}-\d{2}-\d{2})$");
        var first = hits.Keys.FirstOrDefault();
        bool disagreement = revision.Success && (first != null && !first.EndsWith(revision.Value, StringComparison.Ordinal)
            || model.BaseModel != null && !model.BaseModel.EndsWith(revision.Value, StringComparison.OrdinalIgnoreCase));
        // A base repo may be cited by a different derivative with its own name and weights.
        bool lineageOnly = first != null && hits[first] == "base weights"
            && (variants.Length == 0 || Comparable(Leaf(first)) != normalized);
        bool conflict = hits.Count > 1 || disagreement || lineageOnly;
        // Only model variants change the catalog row. Service and routing choices stay in Compare.
        var derivatives = variants.Where(v => v.Category == "model").ToArray();
        ModelName release;
        string reason;
        string group;
        if (first != null && !conflict)
        {
            var c = canonical[first];
            reason = hits[first];
            release = new(c.Id, c.Title);
            group = Compose(release, derivatives).Id;
        }
        else
        {
            var reference = model.Weights ?? (alternatives.Length == 1 ? alternatives[0].Id : null);
            string lab = reference?.Split('/')[0] ?? model.Developer ?? (core.Contains('/') ? core.Split('/')[0] : provider.Id);
            lab = Clean(lab);
            if (lab.Length == 0) lab = provider.Id;
            string suggested = Clean(Leaf(core));
            string title = model.Title ?? Leaf(core).Replace('-', ' ');
            if (variants.Length > 0) title = Leaf(core).Replace('-', ' ');
            if (title.Contains(": ")) title = title[(title.IndexOf(": ", StringComparison.Ordinal) + 2)..];
            if (suggested.Length == 0) suggested = "model-" + Disk.Hash(route)[..8];
            release = new(lab + "/" + suggested, title, true);
            reason = conflict ? "Conflicting evidence · " + string.Join(", ", hits.Keys)
                : "Inferred from " + (reference ?? model.Developer ?? "provider route");
            group = provider.Id + "/" + core + string.Concat(derivatives.Select(v => v.Suffix));
        }
        var name = Compose(release, variants);
        // Unconfirmed names are suggestions, never proof of routing equivalence.
        bool confirm = name.Provisional || reason is "normalized name" or "provider title" or "base weights" or "OpenRouter cross-reference";
        return new(provider, model, route, name, group, reason, confirm, false, false, variants.Select(x => x.Label).ToArray())
        {
            GroupTitle = variants.Length == derivatives.Length ? null : Compose(release, derivatives).Title
        };
    }

    public static ModelName UseCanonical(Offering offer, Canonical canonical)
    {
        var variants = (offer.Provider.Variants ?? []).Where(v => offer.Variants.Contains(v.Label)).ToArray();
        return Compose(new(canonical.Id, canonical.Title), variants);
    }

    private static ModelName Compose(ModelName model, Variant[] variants)
    {
        var id = model.Id;
        var labels = new List<string>();
        // A canonical release can already contain the full stack or a prefix of it.
        var suffixes = variants.Select(v => v.AliasSuffix ?? v.Suffix).ToArray();
        int skip = suffixes.Length;
        while (skip > 0 && !id.EndsWith(string.Concat(suffixes.Take(skip)), StringComparison.OrdinalIgnoreCase)) skip--;
        for (int i = skip; i < variants.Length; i++)
        {
            id += suffixes[i];
            labels.Add(variants[i].Label);
        }
        return labels.Count == 0 ? model : model with { Id = id, Title = $"{model.Title} ({string.Join(", ", labels)})" };
    }
}
