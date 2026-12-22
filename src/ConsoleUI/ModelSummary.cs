using System.Globalization;
using System.Text.Json;

namespace Litectl.ConsoleUI;

internal sealed partial class Tui
{
    internal static IEnumerable<string> ModelSummary(Func<string, JsonElement> read)
    {
        object? Value(string field)
        {
            var value = read(field);
            return Metadata.Present(value) ? Metadata.SafeCurrent(field, value) : null;
        }

        string Tokens(string field) => Value(field) is int n ? n.ToString("N0", CultureInfo.InvariantCulture) : "?";
        string Flag(string field) => Value(field) switch { true => "yes", false => "no", _ => "?" };
        string Rate(string field) => Value(field) is decimal n && n <= decimal.MaxValue / 1_000_000
            ? "$" + (n * 1_000_000).ToString("0.######################", CultureInfo.InvariantCulture) : "?";

        var output = Tokens("max_output_tokens");
        if (output == "?") output = Tokens("max_tokens");
        yield return $"Tokens      {Tokens("max_input_tokens")} context · {output} max output";

        string reasoning = Value("reasoning_effort_levels") switch
        {
            string[] { Length: > 0 } levels => string.Join(", ", levels),
            string[] => Flag("supports_reasoning") + " · no effort levels",
            _ => Flag("supports_reasoning")
        };
        if (Value("default_reasoning_effort") is string effort && effort != "[unrecognized value]")
            reasoning += $" · default {effort}";
        if (Value("thinking_always_on") is true) reasoning += " · always on";
        else if (Value("thinking_on_by_default") is true) reasoning += " · on by default";
        yield return $"Reasoning   {reasoning}";
        yield return $"Features    Vision {Flag("supports_vision")} · Tools {Flag("supports_function_calling")} · Parallel tools {Flag("supports_parallel_function_calling")}";
        string input = Rate("input_cost_per_token"), result = Rate("output_cost_per_token");
        if (input != "?" || result != "?")
            yield return $"Base rates  {input} input · {result} output per million tokens";
    }
}
