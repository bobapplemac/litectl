using System.Text.Json;

namespace Litectl;

internal sealed record Snapshot<T>(T? Data, DateTimeOffset? Fetched = null, string? Error = null, bool Live = false) where T : class
{
    public bool Stale(Settings settings) => Fetched == null || Fetched + settings.CacheLifetime <= DateTimeOffset.UtcNow;

    public string Label(Settings settings)
    {
        if (Fetched == null) return Error ?? "Not fetched";
        var label = Error != null || Stale(settings) ? "Stale" : Live ? "Fresh" : "Cached";
        return $"{label} {Fetched:MM-dd HH:mm} UTC" + (Error == null ? "" : " · " + Error);
    }
}

internal sealed record RepositoryInfo(string Id, string? Base);

internal sealed class BrowseCache(Settings settings, ModelApi api)
{
    private sealed record Entry<T>(int Version, string Scope, DateTimeOffset Time, T Value);
    private string PathFor(string id) => Path.Combine(settings.Cache, id + ".json");

    // JSON nullability does not cover collection elements. Never pass broken entries to the resolver.
    private static bool Usable(object value) => value switch
    {
        Registry r => r.Models.Length > 0
            && r.Models.All(m => m != null && ModelName.Valid(m.Id, m.Title)
                && m.Repositories.All(Deployment.ValidIdentity))
            && r.Routes.Values.All(Deployment.ValidIdentity),
        CatalogSnapshot c => !c.HasCompleteEnvelope
            && c.ObservedIds.All(Deployment.ValidIdentity)
            && c.Models.All(m => m != null && c.ObservedIds.Contains(m.Id)
                && m.AlternateIds.All(Deployment.ValidIdentity) && m.AliasIds.All(Deployment.ValidIdentity)
                && m.Warnings.All(Deployment.ValidIdentity)
                && m.Pricing.Keys.All(Metadata.BasePricing.Contains)
                && m.ModelInfo.Keys.All(Metadata.Fields.ContainsKey)),
        RepositoryInfo r => Litectl.Catalog.Repository(r.Id) == r.Id,
        _ => false
    };

    private Snapshot<T> Read<T>(string id, string scope) where T : class
    {
        try
        {
            var path = PathFor(id);
            if (!File.Exists(path)) return new(null);
            if (new FileInfo(path).Length > 32 * 1024 * 1024) throw new JsonException();
            var entry = JsonSerializer.Deserialize<Entry<T>>(File.ReadAllText(path), Disk.Json);
            if (entry == null || entry.Value == null || entry.Version != 1 || entry.Scope != scope
                || entry.Time > DateTimeOffset.UtcNow) return new(null);
            if (!Usable(entry.Value)) throw new JsonException();
            return new(entry.Value, entry.Time);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(null, Error: "Cache unreadable. Refresh to replace.");
        }
    }

    private async Task<Snapshot<T>> Fetch<T>(string id, string scope, Func<Task<T>> fetch, CancellationToken token) where T : class
    {
        try
        {
            var data = await fetch();
            var now = DateTimeOffset.UtcNow;
            token.ThrowIfCancellationRequested();
            try
            {
                var entry = new Entry<T>(1, scope, now, data);
                Disk.Write(PathFor(id), JsonSerializer.Serialize(entry, Disk.Json));
                return new(data, now, Live: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new(data, now, "Cache could not be saved.", true);
            }
        }
        catch (Exception e) when (e is ApiError or ConfigurationError)
        {
            return Read<T>(id, scope) with { Error = Problems.Describe(e) };
        }
    }

    public Snapshot<Registry> Names() => Read<Registry>("models.dev", "registry");
    public Task<Snapshot<Registry>> RefreshNames(CancellationToken token) =>
        Fetch("models.dev", "registry", async () => Registry.Parse(await api.Registry(token)), token);

    public Snapshot<CatalogSnapshot> Catalog(Manifest manifest)
    {
        try { return Read<CatalogSnapshot>("catalog-" + manifest.Definition.Id, api.CatalogScope(manifest)); }
        catch (ConfigurationError e) { return new(null, Error: e.Message); }
    }

    public async Task<Snapshot<CatalogSnapshot>> Refresh(Manifest manifest, CancellationToken token)
    {
        try
        {
            var scope = api.CatalogScope(manifest);
            return await Fetch("catalog-" + manifest.Definition.Id, scope, async () =>
            {
                var result = await api.Catalog(manifest.Definition, token);
                // Browse data can never prove a disappearance, even on the first read.
                return result with { HasCompleteEnvelope = false, FreshResponse = false };
            }, token);
        }
        catch (ConfigurationError e) { return new(null, Error: e.Message); }
    }

    public async Task<Snapshot<RepositoryInfo>> Repository(string id, bool offline, CancellationToken token)
    {
        if (Litectl.Catalog.Repository(id) != id) throw new ConfigurationError("Invalid repository reference.");
        string file = "hf-" + Disk.Hash(id);
        var cached = Read<RepositoryInfo>(file, id);
        if (offline || !cached.Stale(settings)) return cached;
        return await Fetch(file, id, async () =>
        {
            string path = string.Join('/', id.Split('/').Select(Uri.EscapeDataString));
            var response = await api.Public(new Uri("https://huggingface.co/api/models/" + path), token);
            var verified = Deployment.Text(response, "id");
            if (!id.Equals(verified, StringComparison.OrdinalIgnoreCase)) throw new ConfigurationError("Repository name changed.");
            var source = Deployment.Text(Deployment.Value(response, "cardData"), "base_model");
            return new RepositoryInfo(verified!, Litectl.Catalog.Repository(source));
        }, token);
    }
}
