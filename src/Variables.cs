using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Litectl;

internal sealed class ConfigurationError(string message) : Exception(message);

internal static partial class Variables
{
    [GeneratedRegex(@"(\$)?\$\{([A-Za-z_][A-Za-z0-9_]*)(?::-([^}]*))?\}")]
    private static partial Regex Tokens();

    public static string Expand(string value, Func<string, string?> environment) => Tokens().Replace(value, match =>
    {
        if (match.Groups[1].Success)
            return match.Value[1..];
        string name = match.Groups[2].Value;
        string? found = environment(name);
        if (match.Groups[3].Success && string.IsNullOrEmpty(found))
            return match.Groups[3].Value;
        return !string.IsNullOrEmpty(found) ? found : throw new ConfigurationError($"Environment variable {name} is required.");
    });

    public static JsonNode? ExpandJson(JsonElement value, Func<string, string?> environment) => value.ValueKind switch
    {
        JsonValueKind.Object => new JsonObject(value.EnumerateObject().Select(p =>
            KeyValuePair.Create(p.Name, ExpandJson(p.Value, environment)))),
        JsonValueKind.Array => new JsonArray(value.EnumerateArray().Select(v => ExpandJson(v, environment)).ToArray()),
        JsonValueKind.String => JsonValue.Create(Expand(value.GetString()!, environment)),
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => JsonNode.Parse(value.GetRawText())
    };

    public static void CheckPublic(string template)
    {
        foreach (Match match in Tokens().Matches(template))
            if (!match.Groups[1].Success && !match.Groups[2].Value.StartsWith("PUBLIC_", StringComparison.Ordinal))
                throw new ConfigurationError("Request header and body variables must use the PUBLIC_ prefix.");
    }

    public static void CheckPublicJson(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                    CheckPublicJson(property.Value);
                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                    CheckPublicJson(item);
                break;
            case JsonValueKind.String:
                CheckPublic(value.GetString()!);
                break;
        }
    }

    public static bool IsSecretReference(string? value)
    {
        if (value is null)
            return false;
        Match match = Tokens().Match(value);
        return match.Success && match.Length == value.Length && !match.Groups[1].Success && !match.Groups[3].Success;
    }
}
