using System.Text.Json;
using System.Text.RegularExpressions;

namespace Litectl;

internal static class SupportedParameters
{
    public const string Field = "supported_openai_params";

    private static readonly Dictionary<string, string> Capabilities = new()
    {
        ["supports_function_calling"] = "tools",
        ["supports_tool_choice"] = "tool_choice",
        ["supports_parallel_function_calling"] = "parallel_tool_calls",
        ["supports_response_schema"] = "response_format"
    };

    // Keep adapter-specific names already on the gateway. Only import recognized request parameters.
    public static string[] Names(JsonElement array)
    {
        var names = Metadata.Strings(array);
        if (names.Length > 256 || names.Any(n => !Regex.IsMatch(n, @"^[A-Za-z_][A-Za-z0-9_.-]{0,95}\z")))
            throw new FormatException();
        return names;
    }

    public static void Normalize(Dictionary<string, object> fields)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        if (fields.Remove(Field, out var source) && source is string[] published)
            foreach (string parameter in published)
                switch (parameter)
                {
                    case "streaming": names.Add("stream"); break;
                    case "structured_output" or "structured_outputs": names.Add("response_format"); break;
                    case "tool_calling": names.Add("tools"); break;
                    case "temperature" or "top_p" or "frequency_penalty" or "presence_penalty" or "logit_bias"
                        or "logprobs" or "top_logprobs" or "max_tokens" or "max_completion_tokens" or "seed"
                        or "stop" or "tools" or "parallel_tool_calls" or "tool_choice" or "response_format"
                        or "reasoning" or "reasoning_effort" or "stream" or "stream_options" or "n":
                        names.Add(parameter);
                        break;
                }

        foreach (var (field, parameter) in Capabilities)
            if (fields.GetValueOrDefault(field) is bool supported)
            {
                if (supported) names.Add(parameter);
                else names.Remove(parameter);
            }
        if (fields.GetValueOrDefault("reasoning_effort_levels") is string[] { Length: > 0 }
            && fields.GetValueOrDefault("supports_reasoning") is not false) names.Add("reasoning_effort");
        if (fields.GetValueOrDefault("thinking_always_on") is true) names.Remove("temperature");
        if (names.Count > 0) fields[Field] = names.ToArray();
    }

    // LiteLLM replaces the entire array. Missing evidence must not clear other capabilities.
    public static void Merge(Deployment? row, Dictionary<string, JsonElement> desired, List<string> notes)
    {
        bool mandatory = desired.GetValueOrDefault("thinking_always_on").ValueKind == JsonValueKind.True
            || !desired.ContainsKey("thinking_always_on") && row != null && Deployment.Boolean(row.Info, "thinking_always_on") == true;
        var current = row == null ? default : Changes.Current(row, Field);
        var removed = Capabilities.Where(c => desired.GetValueOrDefault(c.Key).ValueKind == JsonValueKind.False)
            .Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
        if (mandatory) removed.Add("temperature");
        if (!desired.Remove(Field, out var published) && removed.Count == 0) return;
        try
        {
            string[] previous = Metadata.Present(current) ? Names(current) : [];
            string[] additions = Metadata.Present(published) ? Names(published) : [];
            var merged = previous.Union(additions, StringComparer.Ordinal)
                .Except(removed, StringComparer.Ordinal).ToArray();
            if (merged.Length > 256) throw new FormatException();
            if (merged.Length > 0 || previous.Length > 0)
                desired[Field] = JsonSerializer.SerializeToElement(merged);
        }
        catch (FormatException)
        {
            notes.Add("Skipped OpenAI parameters because the list is invalid.");
        }
    }
}
