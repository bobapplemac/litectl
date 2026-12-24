using System.Text.Json;

namespace Litectl;

internal sealed record ViewPreferences(int CatalogSort = 0, int ProviderSort = 0, string? Lab = null, string? Provider = null,
    bool HideAdded = false, bool DynamicOnly = false, bool AllProviders = false, int? MinimumContext = null,
    decimal? MaximumPrice = null, string[]? Capabilities = null, int ModelSort = 0, string ModelFilter = "all")
{
    // Accept r6 backup files. Its default connectedOnly=false was not an explicit opt-in.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? ConnectedOnly { get => null; init { } }

    public static string FileFor(Settings settings) => Path.Combine(settings.Data, "views", settings.Scope + ".json");

    public static ViewPreferences Read(Settings settings, bool strict = false)
    {
        try
        {
            var result = JsonSerializer.Deserialize<ViewPreferences>(File.ReadAllText(FileFor(settings)), Disk.Json);
            if (result != null && result.Valid()) return result;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        if (strict) throw new ConfigurationError("Cannot back up unreadable view preferences.");
        return new();
    }

    public bool Valid() => CatalogSort is >= 0 and <= 2 && ProviderSort is >= 0 and <= 4 &&
        ModelSort is >= 0 and <= 2 && MinimumContext is not <= 0 && MaximumPrice is not < 0 &&
        (ModelFilter is "all" or "included" or "excluded" or "blocked" or "skipped" ||
            ModelFilter.StartsWith("provider/", StringComparison.Ordinal) && ProviderManifest.IsId(ModelFilter[9..])) &&
        (Capabilities == null || Capabilities.All(c => c != null && Metadata.Fields.ContainsKey(c)));

    public void Save(Settings settings) => Disk.Write(FileFor(settings), JsonSerializer.Serialize(this, Disk.Json));
}
