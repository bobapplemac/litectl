namespace Litectl;

internal sealed record Outcome(string Target, string Provider, bool Success, string Result,
    FieldChange[]? Changes = null, string[]? Notes = null, int? Absences = null, string? Alias = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SyncAction? Action { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Changed => Success && Action is not (null or SyncAction.Unchanged);
    // Bind a TUI preview to the exact live route and provider scope, even on its first sync.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? PreviewKey { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ModelTitle { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? RateSummary { get; init; }
}

internal sealed record Intent(ActionKind Kind, string Target, string? Provider = null, ModelName? Name = null, string? NewId = null);

internal sealed record Plan(Intent Intent, Deployment Row, SyncRecord? History, string Alias, Changes Changes,
    Deployment[] Siblings, string Scope, Decision? Decision = null, Offering? Offer = null)
{
    public ActionKind Kind => Intent.Kind;
    public string Id => Row.Id;
    public string Provider => History?.Provider ?? Intent.Provider ?? "";
    public bool? Blocked => Kind switch
    {
        ActionKind.Disable or ActionKind.AutoDisable or ActionKind.OutageDisable or ActionKind.CatalogDisable or ActionKind.PauseModel => true,
        ActionKind.Enable or ActionKind.OutageRecover or ActionKind.ResumeModel => false,
        _ => Row.Blocked
    };

    public bool Same(Plan current) => Intent == current.Intent && Alias == current.Alias && History == current.History
        && Scope == current.Scope && Decision == current.Decision && Litectl.Changes.Same(Row, current.Row)
        && Changes.Notes.SequenceEqual(current.Changes.Notes)
        && Changes.Desired.Count == current.Changes.Desired.Count
        && Changes.Desired.All(k => current.Changes.Desired.TryGetValue(k.Key, out var v) && Litectl.Changes.Equal(k.Value, v, k.Key))
        && Siblings.Length == current.Siblings.Length && Siblings.All(s => current.Siblings.Any(x => Litectl.Changes.Same(s, x)));
}

internal sealed record Preview(Intent Intent, Plan? Plan, string? Problem = null, string? ExistingId = null, ModelName? Collision = null);

internal sealed record WorkProgress(string Stage, string? Detail = null, int Completed = 0, int Total = 0);

internal sealed partial class Manager(Settings settings, ModelApi api, Action<WorkProgress>? progress = null)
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

    public async Task<Preview[]> Preview(IEnumerable<Intent> selection, CancellationToken token,
        Dictionary<string, string>? proposedLabs = null)
    {
        settings.CheckCurrent();
        var state = State.Load(settings);
        if (proposedLabs != null)
        {
            if (!State.ValidLabs(proposedLabs)) throw new ConfigurationError("Invalid lab mapping.");
            state.LabMappings.Clear();
            foreach (var pair in proposedLabs) state.LabMappings.Add(pair.Key, pair.Value);
        }
        var requests = selection.ToArray();
        var files = requests.All(i => i.Kind == ActionKind.Remove)
            ? ProviderFiles.Load(settings.Providers) : Definitions(settings);
        progress?.Invoke(new("Reading LiteLLM inventory"));
        var rows = await api.Inventory(token);
        var routes = new Routes(files, state);
        var cache = new BrowseCache(settings, api);
        var names = new Resolver(cache.Names().Data ?? Registry.Empty,
            files.Providers.TryGetValue("openrouter", out var or) ? cache.Catalog(or).Data : null);
        Dictionary<string, Task<CatalogSnapshot>> reads = [];
        var results = new List<Preview>();
        foreach (var request in requests)
        {
            token.ThrowIfCancellationRequested();
            progress?.Invoke(new("Checking routes", request.Kind == ActionKind.Add ? request.Target :
                rows.FirstOrDefault(r => r.Id == request.Target)?.Alias, results.Count, requests.Length));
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
        var valid = results.Where(p => p.Plan?.Offer != null && !collisions.Contains(p)).Select(p => p.Plan!).ToArray();
        var titles = new DisplayTitles(settings, rows.Select(routes.Bind),
            valid.Select(p => (p.Id, DisplayTitles.BaseTitle(p.Offer!.Name.Title, p.Offer.Provider))));
        return results.Select(p =>
        {
            if (collisions.Contains(p)) return p with { Plan = null, Problem = "Alias collision within the selection." };
            if (p.Plan is not { Offer: { } offer } plan) return p;
            var changes = Changes.Build(plan.Kind == ActionKind.Add ? null : plan.Row,
                titles.Format(offer.Name.Title, offer.Provider), offer.Synthetic ? null : offer.Model, settings.ExposeTemperature);
            return p with { Plan = plan with { Changes = changes } };
        }).ToArray();

        async Task<Preview> Prepare(Intent intent)
        {
            bool add = intent.Kind == ActionKind.Add;
            if (intent.Kind is not (ActionKind.Add or ActionKind.Rename
                or ActionKind.Enable or ActionKind.Disable or ActionKind.Remove))
                throw new ConfigurationError("Unsupported interactive operation.");
            Binding? binding = null;
            if (!add)
            {
                var selected = rows.SingleOrDefault(r => r.Id == intent.Target)
                    ?? throw new ConfigurationError("Deployment no longer visible.");
                binding = routes.Bind(selected);
                if (state.Pending.ContainsKey(selected.Id))
                    throw new ConfigurationError("Review the pending write first.");
                if (intent.Kind == ActionKind.Remove)
                {
                    if (!selected.CanRemove)
                        throw new ConfigurationError("LiteLLM can only remove database deployments. Edit the gateway configuration for this row.");
                    // A direct deletion uses only LiteLLM's concrete database ID. Catalog and sync status are irrelevant.
                    intent = intent with { Provider = binding.Provider?.Id };
                    return new(intent, new(intent, selected, binding.History, selected.Alias, Changes.None,
                        Routes.Siblings(rows, selected), binding.Status.ToString()));
                }
                if (!binding.Included && !(binding.Status == SyncStatus.Excluded && intent.Kind is ActionKind.Enable or ActionKind.Disable))
                    throw new ConfigurationError(binding.Reason);
            }
            var manifest = Enabled(files, add ? intent.Provider : binding?.Provider?.Id);
            var provider = manifest.Definition;
            var link = state.For(provider);
            if (link.Disconnected) throw new ConfigurationError("Resume this provider first.");
            if (intent.Kind is ActionKind.Enable or ActionKind.Disable)
            {
                var target = binding!.Row;
                if (target.Blocked != (intent.Kind == ActionKind.Enable))
                    throw new ConfigurationError("Unknown or unchanged block status.");
                intent = intent with { Provider = provider.Id };
                return new(intent, new(intent, target, binding.History, target.Alias, Changes.None,
                    Routes.Siblings(rows, target), Disk.Hash(manifest.Unresolved)));
            }

            if (!reads.TryGetValue(provider.Id, out var fetch)) reads[provider.Id] = fetch = api.Catalog(provider, token);
            var catalog = await fetch;
            string route = add ? intent.Target : binding!.Lookup(catalog);
            if (binding?.History is { } prior && prior.Route != route) throw new ConfigurationError("The exact route changed.");
            var offer = names.List(provider, catalog).SingleOrDefault(o => o.Route == route);
            if (offer == null && !add && catalog.PublishedAlias(route) is { } published)
                offer = names.Resolve(provider, published) with
                {
                    Route = route, ConfirmIdentity = true, Synthetic = true,
                    Evidence = "Published alias. Retain exact route and leave serving metadata unchanged."
                };
            if (offer == null) throw new ConfigurationError("No eligible live offering for this exact route.");
            if (add && offer.Model.Expired) throw new ConfigurationError("This route or its published price has expired. Check the provider.");
            if (!offer.Synthetic) offer = offer with { Model = await api.Details(provider, offer.Model, token) };
            var candidate = offer;
            offer = state.Apply(candidate) with { IncludeLab = settings.IncludeLab };
            if (intent.Name != null) offer = offer with { Name = intent.Name };
            if (!ModelName.Valid(offer.Name.Id, offer.Name.Title))
                throw new ConfigurationError("Enter a lowercase lab/model and a nonempty display name.");
            var decision = state.Remember(candidate, offer.Name);
            var row = binding?.Row ?? Routes.NewRow(offer, link.Primary, intent.NewId!);
            if (add)
            {
                if (rows.Any(x => x.Id == row.Id) || state.Deployments.ContainsKey(row.Id) || state.Exclusions.ContainsKey(row.Id))
                    throw new ConfigurationError("The proposed ID is already in use.");
                if (state.Pending.Values.Any(p => p.Target == row.Id || p.History?.Provider == provider.Id && p.History.Route == route
                    || string.Equals(p.Alias, offer.Alias, StringComparison.OrdinalIgnoreCase)))
                    throw new ConfigurationError("Review an interrupted operation before adding this route.");
                var equivalents = routes.Equivalents(rows, offer, catalog);
                if (equivalents.Length > 1) throw new ConfigurationError("Several deployments already use this route. Review them individually.");
                if (equivalents.SingleOrDefault() is { } match)
                    return new(intent, null, "An equivalent route exists. " + match.Reason, match.Row.Id);
                await api.VerifyCredential(link.Primary, token);
            }
            if (rows.Any(x => x.Id != row.Id && x.Alias.Equals(offer.Alias, StringComparison.OrdinalIgnoreCase)))
                return new(intent, null, $"Public alias {offer.Alias} is in use. Choose a different offering or correct the identity.", Collision: offer.Name);
            var history = binding?.History is { } current ? current with { Name = offer.Name }
                : new SyncRecord(provider.Id, route, row.Credential, Routes.Fingerprint(row), offer.Name, default);
            return new(intent, new(intent, row, history, offer.Alias, Changes.None, Routes.Siblings(rows, row), api.CatalogScope(manifest), decision, offer));
        }
    }
}
