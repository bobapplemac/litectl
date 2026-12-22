using System.Text.Json;
using static Litectl.Deployment;

namespace Litectl;

internal static class AimlSchema
{
    // Build the fixed public URL ourselves. Never follow catalog URLs, servers or OpenAPI references.
    public static Uri Url(string id) => new("https://api.aimlapi.com/docs-json?model="
        + Uri.EscapeDataString(id) + "&endpoint=openai%2Fchat-completions");

    public static CatalogModel Read(CatalogModel model, JsonElement document)
    {
        var schema = document;
        foreach (var key in new[] { "paths", "/v1/chat/completions", "post", "requestBody", "content", "application/json", "schema" })
            schema = Value(schema, key);
        var alternatives = Value(schema, "anyOf");
        JsonElement[] branches = alternatives.ValueKind switch
        {
            JsonValueKind.Undefined => [schema],
            JsonValueKind.Array when alternatives.GetArrayLength() is > 0 and <= 64 => alternatives.EnumerateArray().ToArray(),
            _ => throw new FormatException()
        };

        var efforts = new List<string>();
        HashSet<string>? shared = null;
        foreach (var branch in branches)
        {
            var properties = Value(branch, "properties");
            var ids = Metadata.Strings(Value(Value(properties, "model"), "enum"));
            if (ids.Length != 1 || ids[0] != model.Id || Value(properties, "messages").ValueKind != JsonValueKind.Object
                || properties.EnumerateObject().Any(p => p.Value.ValueKind != JsonValueKind.Object))
                throw new FormatException();

            // Only advertise ordinary parameters common to all backends. The effort selector
            // accepts alternatives from the exact model's anyOf request contract.
            var names = properties.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            if (shared == null) shared = names;
            else shared.IntersectWith(names);
            if (names.Contains("reasoning_effort"))
            {
                var effort = Value(properties, "reasoning_effort");
                var values = Metadata.EffortNames(Value(effort, "enum"));
                if (Text(effort, "type") != "string" || values.Length == 0) throw new FormatException();
                efforts.AddRange(values);
            }
        }

        if (shared == null || !shared.Contains("reasoning_effort") && efforts.Count != 0)
            throw new FormatException();
        var fields = new Dictionary<string, object>(model.ModelInfo);
        var published = fields.GetValueOrDefault(SupportedParameters.Field) as string[] ?? [];
        fields[SupportedParameters.Field] = published.Concat(shared).Distinct().ToArray();
        fields["reasoning_effort_levels"] = efforts.Distinct().ToArray();
        if (efforts.Count > 0) fields["supports_reasoning"] = true;
        foreach (var (parameter, flag) in new[] { ("tools", "supports_function_calling"),
            ("tool_choice", "supports_tool_choice"), ("parallel_tool_calls", "supports_parallel_function_calling") })
            fields[flag] = shared.Contains(parameter) || published.Contains(parameter);
        SupportedParameters.Normalize(fields);
        return model with { ModelInfo = fields };
    }
}
