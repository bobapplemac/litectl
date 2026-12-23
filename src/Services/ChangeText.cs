using System.Text.Json;

namespace Litectl;

internal static class ChangeText
{
    internal static IEnumerable<string> Differences(IEnumerable<FieldChange> fields)
    {
        foreach (var field in fields)
        {
            if (field.Field == SupportedParameters.Field)
            {
                string[] old = field.Before as string[] ?? [];
                var current = Metadata.Strings(field.After);
                var added = current.Except(old).ToArray();
                var removed = old.Except(current).ToArray();
                if (old.Length == 0 && current.Length == 0) yield return "OpenAI parameters  Set explicit empty list";
                if (added.Length > 0) yield return "Add parameters     " + string.Join(", ", added);
                if (removed.Length > 0) yield return "Remove parameters  " + string.Join(", ", removed);
                continue;
            }
            string Format(JsonElement value)
            {
                if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var n))
                {
                    if (Metadata.BasePricing.Contains(field.Field) && n >= 0 && n <= decimal.MaxValue / 1_000_000)
                        return n == 0 ? "Free" : "$" + (n * 1_000_000).ToString("0.######################", System.Globalization.CultureInfo.InvariantCulture) + "/M";
                    if (field.Field.StartsWith("max_")) return n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
                }
                return Display(value);
            }
            string before = field.Before == null ? "unset" : Format(JsonSerializer.SerializeToElement(field.Before));
            string label = field.Field switch
            {
                "input_cost_per_token" => "Input price", "output_cost_per_token" => "Output price",
                "cache_read_input_token_cost" => "Cache read", "cache_creation_input_token_cost" => "Cache write",
                "max_input_tokens" => "Context", "max_output_tokens" => "Max output", _ => Field(field.Field)
            };
            yield return $"{label,-18} {before} → {Format(field.After)}";
        }
    }

    internal static string Field(string field) => field == SupportedParameters.Field ? "OpenAI parameters" : field.Replace("supports_", "").Replace('_', ' ');
    internal static string Display(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => "unknown",
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Array when value.EnumerateArray().All(x => x.ValueKind == JsonValueKind.String) => string.Join(", ", Metadata.Strings(value)) is { Length: > 0 } list ? list : "none",
        _ => JsonSerializer.Serialize(value)
    };
}
