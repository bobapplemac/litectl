using System.Text.Json;
using System.Text.RegularExpressions;

namespace Litectl;

internal sealed record CatalogModel(string Id, string[] AlternateIds, string[] AliasIds,
    string? Title, string? Developer, string? Weights, string? BaseModel, string? Expiry, string? Retirement,
    string? Replacement, bool ConditionalPricing, IReadOnlyDictionary<string, object> ModelInfo,
    IReadOnlyDictionary<string, object> Pricing, IReadOnlyList<string> Warnings)
{
    // Summary rates are for browsing only. Sync requires verified endpoint pricing.
    public decimal? ListedInput { get; init; }
    public decimal? ListedOutput { get; init; }
    public bool? BackendAvailable { get; init; }
    public bool InvalidParameters { get; init; }
    public bool FreeRoute { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Expired => Past(Retirement) || Past(Expiry);

    // Date-only deadlines cover the full advertised UTC day.
    public static bool Past(string? value)
    {
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var day)) return day < DateOnly.FromDateTime(DateTime.UtcNow);
        return value?.Contains('T') == true && DateTimeOffset.TryParseExact(value,
            ["yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"], System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var instant) && instant <= DateTimeOffset.UtcNow;
    }
}

internal sealed record CatalogSnapshot(IReadOnlyList<CatalogModel> Models, HashSet<string> ObservedIds, bool HasCompleteEnvelope = false)
{
    public bool FreshResponse { get; init; }
    public CatalogModel? Exact(string id) => Models.FirstOrDefault(x => x.Id == id);

    public CatalogModel? PublishedAlias(string id)
    {
        if (ObservedIds.Contains(id)) return Exact(id);
        var found = Models.Where(x => x.AliasIds.Contains(id, StringComparer.Ordinal)).Take(2).ToArray();
        if (found.Length > 1) throw new ConfigurationError("Ambiguous upstream alias.");
        return found.SingleOrDefault();
    }
}

internal static class Catalog
{
    public static CatalogSnapshot Normalize(ProviderDefinition provider, JsonElement root)
    {
        JsonElement array = Metadata.Read(root, provider.Catalog.ModelsPath);
        ProviderManifest.Require(array.ValueKind == JsonValueKind.Array, "Catalog model selector did not return an array.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var models = new List<CatalogModel>();
        foreach (JsonElement row in array.EnumerateArray())
        {
            var idValue = Metadata.Read(row, provider.Catalog.ModelIdPath);
            string? id = idValue.ValueKind == JsonValueKind.String ? idValue.GetString() : null;
            if (string.IsNullOrWhiteSpace(id) || id.Length > 512 || id.Any(char.IsControl) || !ids.Add(id))
                throw new ConfigurationError("Catalog has a missing, invalid or duplicate upstream ID.");
            if (provider.Catalog.Eligibility is { } eligibility)
            {
                try
                {
                    if (!Metadata.Strings(Metadata.Read(row, eligibility.Path)).Contains(eligibility.Contains, StringComparer.Ordinal))
                        continue;
                }
                catch (FormatException)
                {
                    throw new ConfigurationError("Catalog has a missing or invalid eligibility array.");
                }
            }
            models.Add(NormalizeModel(provider, row, id));
        }
        return new(models.AsReadOnly(), ids);
    }

    private static CatalogModel NormalizeModel(ProviderDefinition provider, JsonElement row, string id)
    {
        var fields = new Dictionary<string, object>(StringComparer.Ordinal);
        var pricing = new Dictionary<string, object>(StringComparer.Ordinal);
        var warnings = new List<string>();
        bool invalidParameters = false;
        foreach (var (field, rule) in provider.Metadata)
        {
            try
            {
                if (Metadata.Evaluate(field, rule, row) is { } value)
                    (Metadata.BasePricing.Contains(field) ? pricing : fields)[field] = value;
            }
            catch (Exception error) when (error is FormatException or OverflowException)
            {
                invalidParameters |= SupportedParameters.IsSource(field);
                warnings.Add($"Invalid source value for {field}.");
            }
        }

        if (provider.Diagnostics?.ReasoningToggleIds is { } toggles)
        {
            // Openference lists intensity separately from its documented off switch.
            var reasoning = Deployment.Value(row, "reasoning");
            var control = Deployment.Text(reasoning, "control");
            if (control == "always_on" || fields.GetValueOrDefault("supports_reasoning") is false)
                fields["reasoning_effort_levels"] = Array.Empty<string>();
            else if (!invalidParameters && control == "effort" && Deployment.Boolean(reasoning, "supported") == true
                && fields.GetValueOrDefault("thinking_always_on") is not true
                && fields.GetValueOrDefault("reasoning_effort_levels") is string[] { Length: > 0 } levels
                && toggles.Contains(id, StringComparer.Ordinal) && !levels.Contains("none")
                && reasoning.EnumerateObject().All(p => p.Name is "supported" or "control" or "supported_efforts"))
                fields["reasoning_effort_levels"] = new[] { "none" }.Concat(levels).ToArray();
        }
        SupportedParameters.Normalize(fields);
        string[] alternate = provider.Matching?.AlternateIdPaths?.Select(p => Metadata.Read(row, p))
            .Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!)
            .Where(s => s.Length <= 512 && Deployment.ValidIdentity(s)).Distinct(StringComparer.Ordinal).ToArray() ?? [];
        string[] aliases = [];
        JsonElement aliasValues = provider.Matching?.AliasIdsPath is { } aliasPath ? Metadata.Read(row, aliasPath) : default;
        if (Metadata.Present(aliasValues))
        {
            try
            {
                aliases = Metadata.Strings(aliasValues).Where(Deployment.ValidIdentity)
                    .Distinct(StringComparer.Ordinal).ToArray();
            }
            catch (FormatException)
            {
                throw new ConfigurationError("Catalog has an invalid model alias array.");
            }
        }
        string? expiry = null;
        bool conditionalPricing = false;
        if (provider.Diagnostics is { } diagnostics)
        {
            expiry = Text(diagnostics.ExpiryPath);
            if (diagnostics.ConditionalPricingPath is { } pricePath)
            {
                JsonElement conditions = Metadata.Read(row, pricePath);
                conditionalPricing = Metadata.Present(conditions)
                    && !(conditions.ValueKind == JsonValueKind.Array && conditions.GetArrayLength() == 0);
                if (conditionalPricing && diagnostics.EndpointPricing == null)
                    warnings.Add("Pricing varies by route or usage.");
            }
        }
        string? Text(string? path)
        {
            if (path == null) return null;
            var node = Metadata.Read(row, path);
            var text = node.ValueKind == JsonValueKind.String ? node.GetString() : null;
            return text is { Length: > 0 and <= 512 } && !text.Any(char.IsControl) ? text : null;
        }
        decimal? Listed(string field, string path)
        {
            if (provider.Diagnostics?.EndpointPricing != "openuncensored") return null;
            try { return Metadata.Evaluate(field, new(Path: path), row) as decimal?; }
            catch (Exception e) when (e is FormatException or OverflowException) { return null; }
        }
        var identity = provider.Identity;
        var model = new CatalogModel(id, alternate, aliases, Text(identity?.TitlePath), Text(identity?.DeveloperPath),
            Repository(Text(identity?.WeightsPath)), Repository(Text(identity?.BasePath)), expiry,
            Text(provider.Diagnostics?.RetirementPath), Text(provider.Diagnostics?.ReplacementPath),
            conditionalPricing, fields, pricing, warnings)
        {
            ListedInput = Listed("input_cost_per_token", "$.pricing.prompt"),
            ListedOutput = Listed("output_cost_per_token", "$.pricing.completion"),
            BackendAvailable = provider.Diagnostics?.EndpointPricing == "openuncensored" ? OpenUncensored.Availability(row) : null,
            InvalidParameters = invalidParameters,
            FreeRoute = provider.Diagnostics?.ExpiryPath == "$.free_until" && id.EndsWith("-free", StringComparison.OrdinalIgnoreCase)
                && Metadata.Read(row, "$.is_free").ValueKind == JsonValueKind.True
                && pricing.GetValueOrDefault("input_cost_per_token") is 0m && pricing.GetValueOrDefault("output_cost_per_token") is 0m
        };
        return provider.Diagnostics?.TokenUnitsPath is { } path
            ? TokenUnitPrices.Read(model, Metadata.Read(row, path)) : model;
    }

    public static string? Repository(string? value)
    {
        if (value is null) return null;
        var repo = value.StartsWith("https://huggingface.co/", StringComparison.Ordinal)
            ? value["https://huggingface.co/".Length..].TrimEnd('/') : value;
        return Regex.IsMatch(repo, @"^[a-zA-Z0-9][a-zA-Z0-9_.-]*/[a-zA-Z0-9][a-zA-Z0-9_.-]*\z") ? repo : null;
    }

    public static CatalogModel WithDetails(ProviderDefinition provider, CatalogModel model, JsonElement detail)
    {
        var supplementary = NormalizeModel(provider, detail, model.Id);
        return model with
        {
            InvalidParameters = model.InvalidParameters || supplementary.InvalidParameters,
            ModelInfo = Merge(model.ModelInfo, supplementary.ModelInfo),
            Pricing = Merge(model.Pricing, supplementary.Pricing),
            Expiry = supplementary.Expiry ?? model.Expiry,
            ConditionalPricing = model.ConditionalPricing || supplementary.ConditionalPricing,
            Warnings = model.Warnings.Concat(supplementary.Warnings).Distinct().ToArray()
        };
    }

    private static IReadOnlyDictionary<string, object> Merge(IReadOnlyDictionary<string, object> original,
        IReadOnlyDictionary<string, object> supplementary)
    {
        var values = new Dictionary<string, object>(original, StringComparer.Ordinal);
        foreach (var (field, value) in supplementary)
            values[field] = value;
        return values.AsReadOnly();
    }

}
