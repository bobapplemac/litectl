using System.Text.Json.Nodes;

namespace Litectl;

internal sealed record ProviderRequest(Uri Url, string Method, IReadOnlyDictionary<string, string> Headers, JsonNode? Body)
{
    public static ProviderRequest Resolve(ProviderDefinition provider, string? modelId, Func<string, string?> environment)
    {
        var catalog = provider.Catalog;
        var details = modelId is null ? null : provider.ModelDetails
            ?? throw new ConfigurationError("No model detail request is configured.");
        string url = catalog.Url;
        if (details is not null)
        {
            if (modelId is null or "" or "." or ".." || modelId!.Any(char.IsControl))
                throw new ConfigurationError("Invalid upstream ID for the detail URL.");
            string encoded = Uri.EscapeDataString(modelId);
            if (provider.Diagnostics?.EndpointPricing == "openrouter")
            {
                var parts = modelId.Split('/');
                if (parts.Length != 2 || parts.Any(p => p is "" or "." or ".."))
                    throw new ConfigurationError("Expected an exact publisher/model route.");
                encoded = string.Join("/", parts.Select(Uri.EscapeDataString));
            }
            url = details.Url.Replace("{modelId}", encoded, StringComparison.Ordinal);
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["User-Agent"] = "litectl/" + Program.Revision
        };
        // Request headers and bodies can interpolate public configuration only. Secrets belong to authentication.
        string? PublicValue(string name) => name.StartsWith("PUBLIC_", StringComparison.Ordinal)
            ? environment(name) : throw new ConfigurationError("Request header and body variables must use the PUBLIC_ prefix.");

        var declared = details is null ? catalog.Headers : details.Headers;
        foreach (var (name, source) in declared ?? [])
        {
            string value = Variables.Expand(source, PublicValue);
            if (value.Any(char.IsControl))
                throw new ConfigurationError("A resolved request header contains control characters.");
            headers[name] = value;
        }

        var auth = catalog.Authentication;
        if (auth.Type != "none")
        {
            string credential = Variables.Expand(auth.Value!, environment);
            if (string.IsNullOrWhiteSpace(credential) || credential.Any(char.IsControl))
                throw new ConfigurationError("The catalog authentication value is invalid.");
            headers.Add(auth.Type == "bearer" ? "Authorization" : auth.Header!,
                auth.Type == "bearer" ? "Bearer " + credential : credential);
        }

        return new(new Uri(url), details?.Method ?? catalog.Method, headers.AsReadOnly(),
            Variables.ExpandJson(details is null ? catalog.Body : details.Body, PublicValue));
    }
}
