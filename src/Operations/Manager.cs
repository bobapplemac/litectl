namespace Litectl;

internal sealed record Outcome(string Target, string Provider, bool Success, string Result,
    FieldChange[]? Changes = null, string[]? Notes = null, int? Absences = null, string? Alias = null);

internal sealed record Intent(ActionKind Kind, string Target, string? Provider = null, ModelName? Name = null, string? NewId = null);

internal sealed record Plan(Intent Intent, Deployment Row, Managed Owner, string Alias, Changes Changes,
    Deployment[] Siblings, string Scope, Decision? Decision = null, Offering? Offer = null)
{
    public ActionKind Kind => Intent.Kind;
    public string Id => Row.Id;
    public bool? Blocked => Kind switch
    {
        ActionKind.Disable or ActionKind.AutoDisable => true,
        ActionKind.Enable => false,
        _ => Row.Blocked
    };

    public bool Same(Plan current) => Intent == current.Intent && Alias == current.Alias && Owner == current.Owner
        && Scope == current.Scope && Decision == current.Decision && Litectl.Changes.Same(Row, current.Row)
        && Changes.Notes.SequenceEqual(current.Changes.Notes)
        && Changes.Desired.Count == current.Changes.Desired.Count
        && Changes.Desired.All(k => current.Changes.Desired.TryGetValue(k.Key, out var v) && Litectl.Changes.Equal(k.Value, v, k.Key))
        && Siblings.Length == current.Siblings.Length && Siblings.All(s => current.Siblings.Any(x => Litectl.Changes.Same(s, x)));
}

internal sealed record Preview(Intent Intent, Plan? Plan, string? Problem = null, string? ExistingId = null);

internal sealed partial class Manager(Settings settings, ModelApi api)
{
    private const string Changed = "The target or plan changed. Review a new preview.";

    private static ProviderFiles Definitions(Settings settings)
    {
        var files = ProviderFiles.Load(settings.Providers);
        if (files.Unidentified) throw new ConfigurationError("Fix unidentified provider files before making changes.");
        return files;
    }

    private static Manifest Enabled(ProviderFiles files, string? provider)
    {
        if (provider == null || !files.Providers.TryGetValue(provider, out var manifest) || !manifest.Definition.Enabled)
            throw new ConfigurationError("Provider unavailable or disabled. Check its definition.");
        return manifest;
    }

    public async Task<Preview[]> Preview(IEnumerable<Intent> selection, CancellationToken token)
    {
        settings.CheckCurrent();
        var state = State.Load(settings);
        var files = Definitions(settings);
        var rows = await api.Inventory(token);
        var routes = new Routes(files, state);
        var cache = new BrowseCache(settings, api);
        var names = new Resolver(cache.Names().Data ?? Registry.Empty,
            files.Providers.TryGetValue("openrouter", out var or) ? cache.Catalog(or).Data : null);
        Dictionary<string, Task<CatalogSnapshot>> reads = [];
        var results = new List<Preview>();
        foreach (var request in selection)
        {
            var intent = request.Kind == ActionKind.Add && request.NewId == null
                ? request with { NewId = Guid.NewGuid().ToString() } : request;
            try { results.Add(await Prepare(intent)); }
            catch (Exception e) when (e is ConfigurationError or ApiError)
            {
                results.Add(new(intent, null, Problems.Describe(e)));
            }
        }
        var collisions = results.Where(x => x.Plan?.Offer != null).GroupBy(x => x.Plan!.Alias, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
        return results.Select(p => collisions.Contains(p) ? p with { Plan = null, Problem = "Alias collision within the selection." } : p).ToArray();

        async Task<Preview> Prepare(Intent intent)
        {
            bool add = intent.Kind == ActionKind.Add;
            if (intent.Kind is not (ActionKind.Add or ActionKind.Adopt or ActionKind.Rename or ActionKind.Release
                or ActionKind.Enable or ActionKind.Disable or ActionKind.Remove))
                throw new ConfigurationError("Unsupported interactive operation.");
            Binding? binding = null;
            if (!add)
            {
                var selected = rows.SingleOrDefault(r => r.Id == intent.Target)
                    ?? throw new ConfigurationError("Deployment no longer visible.");
                binding = routes.Bind(selected);
                var expected = intent.Kind == ActionKind.Adopt ? Ownership.Unmanaged : Ownership.Managed;
                if (binding.Ownership != expected) throw new ConfigurationError($"Requires {expected} status. {binding.Reason}");
            }
            var manifest = Enabled(files, add ? intent.Provider : binding?.Provider?.Id);
            var provider = manifest.Definition;
            var link = state.For(provider);
            if (link.Disconnected) throw new ConfigurationError("Reconnect this provider first.");
            Deployment[] Siblings(Deployment item) => rows.Where(x => x.Id != item.Id &&
                x.Alias.Equals(item.Alias, StringComparison.OrdinalIgnoreCase)).ToArray();

            if (intent.Kind is ActionKind.Enable or ActionKind.Disable or ActionKind.Remove or ActionKind.Release)
            {
                var target = binding!.Row;
                if (intent.Kind is ActionKind.Enable or ActionKind.Disable && target.Blocked != (intent.Kind == ActionKind.Enable))
                    throw new ConfigurationError("Unknown or unchanged block status.");
                return new(intent, new(intent, target, binding.Owner!, target.Alias, Changes.None, Siblings(target),
                    Disk.Hash(manifest.Unresolved)));
            }

            if (!reads.TryGetValue(provider.Id, out var fetch)) reads[provider.Id] = fetch = api.Catalog(provider, token);
            var catalog = await fetch;
            string route = add ? intent.Target : binding!.Lookup(catalog);
            if (binding?.Owner is { } prior && prior.Route != route) throw new ConfigurationError("The exact route changed.");
            var offer = names.List(provider, catalog).SingleOrDefault(o => o.Route == route);
            if (offer == null && !add && catalog.PublishedAlias(route) is { } published)
                offer = names.Resolve(provider, published) with
                {
                    Route = route, ConfirmIdentity = true, Synthetic = true,
                    Evidence = "Published alias. Retain exact route and leave serving metadata unchanged."
                };
            if (offer == null) throw new ConfigurationError("No eligible live offering for this exact route.");
            if (!offer.Synthetic) offer = offer with { Model = await api.Details(provider, offer.Model, token) };
            var candidate = offer;
            offer = state.Apply(candidate);
            if (intent.Name != null) offer = offer with { Name = intent.Name };
            if (!ModelName.Valid(offer.Name.Id, offer.Name.Title))
                throw new ConfigurationError("Enter a lowercase lab/model and a nonempty display name.");
            var decision = new Decision(offer.Name, candidate.Name, State.Evidence(candidate));
            var row = binding?.Row ?? Routes.NewRow(offer, link.Primary, intent.NewId!);
            if (add)
            {
                if (rows.Any(x => x.Id == row.Id) || state.Deployments.ContainsKey(row.Id))
                    throw new ConfigurationError("The proposed ID is already in use.");
                if (state.Pending.Values.Any(p => p.Target == row.Id || p.Owner?.Provider == provider.Id && p.Owner.Route == route
                    || string.Equals(p.Alias, offer.Alias, StringComparison.OrdinalIgnoreCase)))
                    throw new ConfigurationError("Review an interrupted operation before adding this route.");
                var equivalents = routes.Equivalents(rows, offer, catalog);
                if (equivalents.Length > 1) throw new ConfigurationError("Several deployments already use this route. Review them individually.");
                if (equivalents.SingleOrDefault() is { } match)
                    return new(intent, null, "An equivalent route exists. " + match.Reason, match.Row.Id);
                await api.VerifyCredential(link.Primary, token);
            }
            if (rows.Any(x => x.Id != row.Id && x.Alias.Equals(offer.Alias, StringComparison.OrdinalIgnoreCase)))
                throw new ConfigurationError($"Public alias {offer.Alias} is in use. Choose a different offering or correct the identity.");
            var owner = binding?.Owner is { } current ? current with { Name = offer.Name }
                : new Managed(provider.Id, route, row.Credential, Routes.Fingerprint(row), offer.Name, default);
            var changes = Changes.Build(add ? null : row, offer.Name, offer.Synthetic ? null : offer.Model);
            return new(intent, new(intent, row, owner, offer.Alias, changes, Siblings(row), api.CatalogScope(manifest), decision, offer));
        }
    }
}
