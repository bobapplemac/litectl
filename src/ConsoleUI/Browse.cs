using System.Globalization;
using System.Text.Json;

namespace Litectl.ConsoleUI;

internal sealed partial class Tui
{
    private bool connectedOnly;
    private readonly HashSet<string> capabilities = [];
    private int? minimumContext;
    private decimal? maximumPrice;

    private View Models() => new("Find a model",
        [
            new("all", "Search models", () => Search()),
            new("browse", "Browse catalogs", () => nav.Push(() => new("Browse catalogs",
            [
                new("lab", "Browse by lab", () => nav.Push(() => new("Labs", offers.Where(o => !o.Dynamic)
                    .Select(o => o.Lab).Distinct().Order().Select(lab => new Choice(lab, lab, () => Search(lab: lab))), null), results: true)),
                new("provider", "Browse by provider", () => nav.Push(() => new("Catalogs",
                    files.Providers.Values.Where(v => v.Definition.Enabled).Select(v => new Choice(v.Definition.Id, v.Definition.DisplayName,
                        () => Search(provider: v.Definition.Id)))))),
                new("dynamic", "Routers and rolling aliases", () => Search(dynamic: true)),
            ]))),
            new("filter", Filters() == "none" ? "Filters" : "Filters   " + Filters(), FilterMenu),
            new("refresh", "Refresh all catalogs", () => Refresh("*"))
        ],
        [$"{offers.Where(o => !o.Dynamic).DistinctBy(o => o.Group).Count()} model groups across {catalogs.Count} providers",
         $"models.dev   {names.Label(settings)}"]);

    private string Filters()
    {
        List<string> parts = [];
        if (connectedOnly) parts.Add("connected");
        if (minimumContext != null) parts.Add($"context >= {minimumContext}");
        if (maximumPrice != null) parts.Add($"input <= ${maximumPrice}/M");
        parts.AddRange(capabilities.Select(Field));
        return parts.Count == 0 ? "none" : string.Join(", ", parts);
    }

    private void FilterMenu()
    {
        Choice Check(string label, bool selected, Action toggle) => new(label, (selected ? "[x] " : "[ ] ") + label, toggle);
        string[] options = ["supports_vision", "supports_function_calling", "supports_reasoning", "supports_response_schema", "supports_prompt_caching"];
        nav.Push(() => new("Model filters",
            [
                Check("Connected providers only", connectedOnly, () => connectedOnly = !connectedOnly),
                .. options.Select(key => Check(Field(key), capabilities.Contains(key), () =>
                    { if (!capabilities.Remove(key)) capabilities.Add(key); })),
                new("context", "Minimum context", () => nav.Ask("Minimum tokens · blank clears", minimumContext?.ToString() ?? "", text =>
                {
                    minimumContext = text == "" ? null : int.TryParse(text, out int n) && n > 0 ? n : throw new ConfigurationError("Use a positive token count.");
                })),
                new("price", "Maximum input USD per million", () => nav.Ask("Maximum USD/M · blank clears", maximumPrice?.ToString(CultureInfo.InvariantCulture) ?? "", text =>
                {
                    maximumPrice = text == "" ? null : decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) && n >= 0
                        ? n : throw new ConfigurationError("Use a nonnegative price in USD.");
                })),
                new("clear", "Clear filters", () => { capabilities.Clear(); minimumContext = null; maximumPrice = null; connectedOnly = false; })
            ], [Filters(), "Unknown values do not pass active filters. Esc returns to browsing."]));
    }

    private static JsonElement Fact(Offering o, string field)
    {
        if (o.Synthetic) return default;
        var source = Metadata.BasePricing.Contains(field) ? o.Model.Pricing : o.Model.ModelInfo;
        return source.TryGetValue(field, out var value) ? JsonSerializer.SerializeToElement(value) : default;
    }

    private static decimal? Number(Offering o, string field)
    {
        var value = Fact(o, field);
        return value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number) ? number : null;
    }

    private static decimal? PerMillion(Offering o, string field) =>
        !o.Model.ConditionalPricing && Number(o, field) is decimal n && n <= decimal.MaxValue / 1_000_000
            ? n * 1_000_000 : null;

    private bool Eligible(Offering o) => (!connectedOnly || state.Connected(o.Provider, credentials))
        && (minimumContext == null || Number(o, "max_input_tokens") >= minimumContext)
        && (maximumPrice == null || PerMillion(o, "input_cost_per_token") <= maximumPrice)
        && capabilities.All(c => Fact(o, c).ValueKind == JsonValueKind.True);

    private IEnumerable<Offering> Filtered(string? lab, string? provider, bool dynamic) => offers.Where(o =>
        o.Dynamic == dynamic && (lab == null || o.Lab == lab) && (provider == null || o.Provider.Id == provider) && Eligible(o));

    private static string Keywords(Offering o) =>
        string.Join(' ', [o.Name.Title, o.Route, o.Alias, o.Model.Title ?? "", .. o.Model.AliasIds, .. o.Model.AlternateIds]);

    private void Search(string? lab = null, string? provider = null, bool dynamic = false)
    {
        string title = dynamic ? "Dynamic routes" : lab ?? provider ?? "All models";
        nav.Push(() => new(title, Filtered(lab, provider, dynamic).GroupBy(o => o.Group).Select(group =>
        {
            var main = group.OrderBy(x => x.Variants.Length).ThenBy(x => x.Synthetic).First();
            int n = group.Select(o => o.Provider.Id).Distinct().Count();
            string label = $"{main.Name.Title}   {main.Lab}   ·   {n} provider{(n == 1 ? "" : "s")}";
            return new Choice(group.Key, label, () => Compare(group.Key), string.Join(' ', group.Select(Keywords)));
        }), Filters() == "none" ? null : [Filters()],
            Crumb: title == "All models" ? "Search" : null), results: true);
    }

    private string Registered(Offering offer)
    {
        if (!online) return "unknown";
        var matching = deployments.Where(b => b.Provider?.Id == offer.Provider.Id && Routes.Matches(b.Row, offer.Provider, offer.Route)).ToArray();
        return matching.Length == 0 ? "available" : $"{matching.Length} registered";
    }

    private static string Price(Offering o, string field = "input_cost_per_token") =>
        PerMillion(o, field) is decimal n ? "$" + n.ToString("0.########", CultureInfo.InvariantCulture) : "?";

    private void Compare(string group)
    {
        nav.Push(() =>
        {
            var list = offers.Where(o => o.Group == group && Eligible(o)).OrderBy(o => o.Provider.Id).ThenBy(o => o.Synthetic).ToArray();
            return new(group, list.Select(o => new Choice(o.Key,
                $"{o.Provider.DisplayName}   {o.Label}   {Price(o)}/{Price(o, "output_cost_per_token")}   {Number(o, "max_input_tokens")?.ToString() ?? "?"}   {Registered(o)}   {o.Route}",
                () => Detail(o.Key), Keywords(o))),
                ["Variant · input/output USD per million · context · status · exact ID",
                    .. list.GroupBy(o => o.Alias, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
                        .Select(g => "Shared alias · compare routes before adding " + g.Key)],
                Crumb: list.FirstOrDefault()?.Name.Title);
        });
    }

    private static string Field(string field) => field.Replace("supports_", "").Replace('_', ' ');
    private static string Display(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => "unknown",
        JsonValueKind.String => value.GetString()!,
        _ => JsonSerializer.Serialize(value)
    };

    private IEnumerable<string> OfferLines(Offering o)
    {
        var name = state.For(o.Provider).Primary;
        yield return o.Alias;
        yield return $"{o.Provider.DisplayName} · {o.Label} · {Registered(o)} · {catalogs[o.Provider.Id].Label(settings)}";
        yield return "Exact upstream   " + o.Route;
        yield return $"Credential   {name} · {credentials.Status(name)}";
        yield return (o.ConfirmIdentity ? "Review   " : "Identity   ") + o.Evidence;
        if (o.Suggested != null) yield return "New suggestion   " + o.Suggested.Id + " · " + o.Suggested.Title;
        if (o.Model.Weights != null) yield return "Weights   " + o.Model.Weights;
        if (o.Model.BaseModel != null) yield return "Lineage   " + o.Model.BaseModel;
        if (o.Synthetic) yield return "Selectable route. No independently verified rates or capabilities.";
        else
        {
            yield return "USD per million   input " + Price(o) + "   output " + Price(o, "output_cost_per_token");
            if (o.Model.Expiry != null) yield return "Expiry   " + o.Model.Expiry;
            if (o.Model.Retirement != null) yield return "Retires   " + o.Model.Retirement;
            if (o.Model.Replacement != null) yield return "Replacement   " + o.Model.Replacement;
            foreach (string field in Metadata.Fields.Keys.Where(f => f != Metadata.DisplayNameField))
                yield return Field(field) + "   " + Display(Fact(o, field));
            foreach (var warning in o.Model.Warnings) yield return warning;
        }
    }

    private void Detail(string key) => nav.Push(() =>
    {
        var o = offers.FirstOrDefault(o => o.Key == key);
        if (o == null) return new("Offering unavailable", [], ["Refresh or choose another route."]);
        List<Choice> choices = [new("provider", "Provider and credentials", () => Provider(o.Provider.Id))];
        if (!offline)
        {
            if (!settings.Configured) choices.Insert(0, new("setup", "Connect to LiteLLM", () => Setup(returnToOffering: true)));
            else if (state.For(o.Provider).Disconnected)
                choices.Insert(0, new("resume", "Resume provider", () =>
                    ReviewConnection(o.Provider, state.For(o.Provider).Primary, ConnectionAction.Resume, nav.Page)));
            else if (!state.Connected(o.Provider, credentials))
                choices.Insert(0, new("connect", $"Connect {o.Provider.DisplayName}", () => ConnectionMenu(o.Provider)));
            else choices.Insert(0, new("add", "Preview registration", () => Preview(new(ActionKind.Add, o.Route, o.Provider.Id))));
        }
        if ((o.Model.Weights ?? o.Model.BaseModel) is { } repo)
            choices.Add(new("hf", "Check Hugging Face reference", () => Run("Checking " + repo,
                ct => cache.Repository(repo, offline, ct), result => nav.Message("Repository", result.Label(settings),
                result.Data?.Id ?? "No verified reference", "Base   " + (result.Data?.Base ?? "unknown")))));
        choices.Insert(1, new("details", "Technical details", () => nav.Message("Technical details", OfferLines(o).ToArray())));
        return new(o.Name.Title, choices,
            [o.Alias, $"{Registered(o)} · {Number(o, "max_input_tokens")?.ToString() ?? "?"} context tokens",
             $"USD per million   input {Price(o)}   output {Price(o, "output_cost_per_token")}",
             .. o.ConfirmIdentity ? new[] { "Check name · " + o.Evidence } : []],
            Crumb: o.Provider.DisplayName + (o.Variants.Length == 0 ? "" : " · " + o.Label));
    });
}
