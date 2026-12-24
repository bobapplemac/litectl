using System.Globalization;
using System.Text.Json;

namespace Litectl.ConsoleUI;

internal sealed partial class Tui
{
    private bool allProviders;
    private readonly HashSet<string> capabilities = [];
    private int? minimumContext;
    private decimal? maximumPrice;

    private string? labFilter, providerFilter;
    private bool hideAdded, dynamicOnly;
    private int catalogSort, providerSort;
    private int catalogWidth = 74;

    private View Catalog() => Results(null);

    private bool ShowAllProviders => offline || !settings.Configured || allProviders;
    private bool Connected(ProviderDefinition p) => state.Connected(p, credentials);
    private string ScopeLabel(string? provider) => (provider ?? providerFilter) is { } id
        ? files.Providers.GetValueOrDefault(id)?.Definition.DisplayName ?? id
        : ShowAllProviders ? "All providers" : "Connected providers";

    private void PickProvider()
    {
        void Set(string? id, bool all = false)
        {
            providerFilter = id;
            allProviders = all;
            nav.Back();
        }
        nav.Push(() => new("Provider", [
            .. offline || !settings.Configured ? Array.Empty<Choice>() : [new("connected", "Connected providers", () => Set(null))],
            new("all", "All providers", () => Set(null, true)),
            .. AvailableProviders().Select(p => new Choice("provider/" + p.Id, p.DisplayName + ConnectionLabel(p), () => Set(p.Id)))
        ]), results: true);
    }

    private string ConnectionLabel(ProviderDefinition p) =>
        !settings.Configured || offline || Connected(p) ? "" : " · " + ProviderStatus(p);

    private void PickLab(string? provider)
    {
        void Set(string? lab)
        {
            labFilter = lab;
            if (lab != null) dynamicOnly = false;
            nav.Back();
        }
        nav.Push(() => new("Lab", [
            new("any", "All labs", () => Set(null)),
            .. offers.Where(o => !o.Dynamic && InScope(o.Provider, provider)).Select(o => o.Lab).Distinct().Order()
                .Select(l => new Choice(l, l, () => Set(l)))
        ]), results: true);
    }

    private string Filters(string? provider)
    {
        List<string> parts = [ScopeLabel(provider)];
        if (labFilter != null) parts.Add(labFilter);
        if (hideAdded) parts.Add("not added");
        if (dynamicOnly) parts.Add("routers and rolling aliases");
        if (minimumContext != null) parts.Add($"context >= {minimumContext}");
        if (maximumPrice != null) parts.Add($"listed input <= ${maximumPrice}/M");
        parts.AddRange(capabilities.Select(Field));
        return string.Join(" · ", parts);
    }

    private void FilterMenu(string? provider)
    {
        var parent = nav.Page;
        Choice Check(string label, bool selected, Action toggle) =>
            new(label, (selected ? "[x] " : "[ ] ") + label, toggle, Toggle: true);
        void Reset()
        {
            if (provider == null) { providerFilter = null; allProviders = false; }
            labFilter = null;
            dynamicOnly = hideAdded = false;
            capabilities.Clear();
            minimumContext = null;
            maximumPrice = null;
        }
        (string Key, string Label)[] options = [
            ("supports_function_calling", "Tool calling"), ("supports_reasoning", "Reasoning"),
            ("supports_vision", "Vision"), ("supports_response_schema", "Structured output"),
            ("supports_prompt_caching", "Prompt caching")];
        nav.Push(() => new("Model filters",
            [
                .. provider == null ? new Choice[] { new("provider", "Provider             " + ScopeLabel(null), PickProvider) } : [],
                new("lab", "Lab                  " + (labFilter ?? "All"), () => PickLab(provider)),
                new("context", "Minimum context      " + (minimumContext?.ToString("N0") ?? "Any"), () => nav.Ask("Minimum tokens · blank clears", minimumContext?.ToString() ?? "", text =>
                {
                    minimumContext = text == "" ? null : int.TryParse(text, out int n) && n > 0 ? n : throw new ConfigurationError("Use a positive token count.");
                })),
                new("price", "Maximum input price  " + (maximumPrice == null ? "Any" : $"${maximumPrice}/M"), () => nav.Ask("Maximum listed input USD per million · blank clears", maximumPrice?.ToString(CultureInfo.InvariantCulture) ?? "", text =>
                {
                    maximumPrice = text == "" ? null : decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) && n >= 0
                        ? n : throw new ConfigurationError("Use a nonnegative price in USD.");
                })),
                Check("Hide already added models", hideAdded, () => hideAdded = !hideAdded),
                .. options.Select(pair => Check(pair.Label, capabilities.Contains(pair.Key), () =>
                    { if (!capabilities.Remove(pair.Key)) capabilities.Add(pair.Key); })),
                Check("Routers and rolling aliases only", dynamicOnly, () => { dynamicOnly = !dynamicOnly; labFilter = null; }),
                new("clear", "Reset filters", Reset)
            ], [$"{parent.Matches(parent.Content()).Count(c => c.Id != AddProviderId && c.Id != "+browse")} matching models" +
                (parent.Query == "" ? "" : " · Search  " + parent.Query)],
            "[Space] Toggle  [Enter] Select  [Esc] Back"));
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

    private static decimal? PerMillion(Offering o, string field, bool listed = false)
    {
        if (o.Synthetic || o.Model.Expired || !listed && o.Model.ConditionalPricing) return null;
        decimal? rate = null;
        if (listed) rate = field == "input_cost_per_token" ? o.Model.ListedInput : o.Model.ListedOutput;
        rate ??= Number(o, field);
        return rate is >= 0 and <= decimal.MaxValue / 1_000_000 ? rate * 1_000_000 : null;
    }

    private bool InScope(ProviderDefinition p, string? provider) =>
        (provider ?? providerFilter) is { } id ? id == p.Id : ShowAllProviders || Connected(p);

    private bool Eligible(Offering o) =>
        (minimumContext == null || Number(o, "max_input_tokens") >= minimumContext)
        && (maximumPrice == null || PerMillion(o, "input_cost_per_token", listed: true) <= maximumPrice)
        && capabilities.All(c => Fact(o, c).ValueKind == JsonValueKind.True);

    private static bool Matches(Binding b, Offering o) =>
        b.Provider?.Id == o.Provider.Id && Routes.Matches(b.Row, o.Provider, o.Route);

    private IEnumerable<Binding> Matches(Offering o) => deployments.Where(b => Matches(b, o));

    internal static string CatalogMarker(IEnumerable<Offering> visible, Binding[] inventory) =>
        visible.Any(o => inventory.Any(b => Matches(b, o))) ? "✓ " : "  ";

    private IEnumerable<Offering> Filtered(string? provider) => offers.Where(o =>
        o.Dynamic == dynamicOnly && (labFilter == null || o.Lab == labFilter)
        && InScope(o.Provider, provider)
        && Eligible(o) && (!hideAdded || !online || !Matches(o).Any()));

    private static string Keywords(Offering o) =>
        string.Join(' ', [o.Name.Title, o.Name.Id, o.Route, o.Alias, o.Model.Title ?? "", .. o.Model.AliasIds, .. o.Model.AlternateIds]);

    private void Search(string provider) => nav.Push(() => Results(provider), results: true);

    private View Results(string? provider)
    {
        bool single = (provider ?? providerFilter) != null;
        int width = catalogWidth - 2; // Reserve the same space for checked and unchecked rows.
        bool showLab = !single || width >= 86;
        int sort = single ? providerSort : catalogSort;
        if (!showLab && sort == 1) sort = 0;
        var groups = Filtered(provider).GroupBy(o => o.Group).Select(g => new
        {
            Items = g, Main = g.OrderBy(o => o.Synthetic).ThenBy(o => o.Variants.Length).First(),
            Count = g.Select(o => o.Provider.Id).Distinct().Count(), Words = string.Join(' ', g.Select(Keywords))
        });
        var sorted = sort switch
        {
            1 => groups.OrderBy(g => g.Main.Lab).ThenBy(g => g.Main.CatalogTitle),
            2 when single => groups.OrderByDescending(g => Number(g.Main, "max_input_tokens")).ThenBy(g => g.Main.CatalogTitle),
            3 or 4 => groups.OrderBy(g => PerMillion(g.Main, sort == 3 ? "input_cost_per_token" : "output_cost_per_token", listed: true) ?? decimal.MaxValue)
                .ThenBy(g => g.Main.CatalogTitle),
            2 => groups.OrderByDescending(g => g.Count).ThenBy(g => g.Main.CatalogTitle),
            _ => groups.OrderBy(g => g.Main.CatalogTitle)
        };
        string by = sort switch { 1 => "Lab", 2 => single ? "Context" : "Providers", 3 => "Input", 4 => "Output", _ => "Model" };
        string Column(string name) => name == by ? name + (sort == 2 ? " ↓" : " ↑") : name;
        void Sort()
        {
            if (single) providerSort = !showLab && sort == 0 ? 2 : (sort + 1) % 5;
            else catalogSort = (catalogSort + 1) % 3;
        }
        var lines = new List<string>();
        var used = catalogs.Where(c => InScope(files.Providers[c.Key].Definition, provider))
            .Where(c => c.Value.Data != null).ToArray();
        var stale = used.Where(c => c.Value.Stale(settings) || c.Value.Error != null).Select(c => c.Key).ToArray();
        if (stale.Length > 0) lines.Add("Stale · " + string.Join(", ", stale) + " · [F4] Refresh");
        else if (used.Any(c => !c.Value.Live)) lines.Add("Cached · oldest refresh " + Age(used.Min(c => c.Value.Fetched)));
        lines.Add(Filters(provider) + ((provider ?? providerFilter) is { } id && files.Providers.TryGetValue(id, out var f)
            ? ConnectionLabel(f.Definition) : ""));
        if (!single && !ShowAllProviders && !AvailableProviders().Any(Connected))
        {
            bool checking = credentials.Listing == Access.Untested && loading > 0;
            lines.Add(checking ? "Checking provider connections…" : "No connected providers");
            return new("Catalog", checking ? [] : [
                new(AddProviderId, "+ Add provider", AddProvider),
                new("+browse", "Browse all providers", () => allProviders = true)
            ], lines, "[F3] Filter  [F4] Refresh  [Enter] Select",
                Sort, FilterMenu: () => FilterMenu(null), Refresh: () => Refresh("*"));
        }
        if (single) lines.Add("Listed USD per million tokens   ·   * Variable   ~ Estimate   — Unknown");
        int labWidth = Math.Clamp(width / 4, 8, 18);
        int titleWidth = Math.Clamp(width - labWidth - 15, 10, 40);
        bool Unlinked(ProviderDefinition p) => online && !Connected(p);
        if (!single && ShowAllProviders && AvailableProviders().Any(Unlinked)) lines.Add("○ Available only through unconnected providers");
        const string controls = "[F2] Sort  [F3] Filter  [F4] Refresh  ";
        return new(provider ?? "Catalog", sorted.Select(g => new Choice(g.Items.Key,
            (g.Items.All(o => Unlinked(o.Provider)) ? "○ " : online ? CatalogMarker(g.Items, deployments) : "  ") +
            (single ? ProviderRow(g.Main, width)
                : $"{Frame.CatalogCell(g.Main.CatalogTitle, titleWidth)}  {Frame.Cell(g.Main.Lab, labWidth)}  {g.Count,5}"),
            () => OpenOffers(g.Items.ToArray(), g.Main.CatalogTitle), g.Words,
            Hint: g.Items.Count() == 1 ? controls + "[Enter] Details  [Esc] Back" : controls + "[Enter] Compare  [Esc] Back")),
            lines, controls + "[Esc] Back", Sort, FilterMenu: () => FilterMenu(provider), Refresh: () => Refresh(provider ?? providerFilter ?? "*"),
            Header: single ? "    " + ProviderColumns(width, Column("Model"), Column("Lab"), Column("Context"), Column("Input"), Column("Output"))
                : $"    {Frame.Cell(Column("Model"), titleWidth)}  {Frame.Cell(Column("Lab"), labWidth)}  {Column("Providers")}");
    }

    internal static string ProviderRow(Offering o, int width) =>
        ProviderColumns(width, o.CatalogTitle, o.Lab, Number(o, "max_input_tokens")?.ToString("N0", CultureInfo.InvariantCulture) ?? "—",
            Price(o, listed: true), Price(o, "output_cost_per_token", listed: true));

    private static string ProviderColumns(int width, string model, string lab, string context, string input, string output)
    {
        int labWidth = width >= 86 ? Math.Min(18, width - 76) : 0;
        int modelWidth = Math.Clamp(width - 33 - (labWidth == 0 ? 0 : labWidth + 2), 12, 64);
        string name = Frame.CatalogCell(model, modelWidth);
        if (labWidth > 0) name += "  " + Frame.Cell(lab, labWidth);
        // Never show a clipped numeric value as if it were a complete price.
        if (context.Length > 10) context = "…";
        if (input.Length > 10) input = "…";
        if (output.Length > 10) output = "…";
        return $"{name} {context,10} {input,10} {output,10}";
    }

    private string Registered(Offering offer) => !online ? "unknown" : Matches(offer).Any() ? "Added" : "Available";

    private static string Price(Offering o, string field = "input_cost_per_token", bool listed = false)
    {
        if (PerMillion(o, field, listed) is not decimal n)
            return !listed && o.Model.ConditionalPricing && !o.Synthetic && !o.Model.Expired && o.Model.Pricing.Count != 0 ? "Varies" : "—";
        bool variable = o.Model.ConditionalPricing || o.Model.ModelInfo.ContainsKey("off_peak_pricing");
        if (n == 0) return listed && variable ? "$0*" : "Free";
        string prefix = o.Model.Warnings.Contains(EndpointPrices.Estimate) ? "~$" : "$";
        return prefix + n.ToString("0.######################", CultureInfo.InvariantCulture) + (listed && variable ? "*" : "");
    }

    private void OpenOffers(Offering[] list, string title)
    {
        void Show(Offering[] items)
        {
            if (items.Length == 1) Detail(items[0]);
            else Compare(items, title);
        }

        if (offline || !list.Any(o => !o.Synthetic && o.Provider.Diagnostics is { EndpointPricing: not null } or { AimlChatSchema: true })) { Show(list); return; }
        var reader = api;
        Run("Checking rates and capabilities", async ct =>
        {
            for (int i = 0; i < list.Length; i++)
            {
                var o = list[i];
                if (!o.Synthetic && o.Provider.Diagnostics is { EndpointPricing: not null } or { AimlChatSchema: true })
                {
                    ReportProgress(new("Reading model details", o.Provider.DisplayName));
                    list[i] = o with { Model = await reader.Details(o.Provider, o.Model, ct) };
                }
            }
            return list;
        }, Show);
    }

    private void Compare(Offering[] items, string title)
    {
        int order = 0;
        nav.Push(() =>
        {
            var sorted = order switch
            {
                1 => items.OrderBy(o => PerMillion(o, "input_cost_per_token") ?? decimal.MaxValue),
                2 => items.OrderBy(o => PerMillion(o, "output_cost_per_token") ?? decimal.MaxValue),
                3 => items.OrderByDescending(o => Number(o, "max_input_tokens")),
                _ => items.OrderBy(o => o.Provider.DisplayName).ThenBy(o => o.Synthetic)
            };
            string by = new[] { "Provider", "Input", "Output", "Context" }[order];
            static string Columns(string name, string variant, string context, string input, string output) =>
                $"{Frame.Cell(name, 16)} {Frame.Cell(variant, 21)} {context,9} {input,10} {output,10}";
            return new(title, sorted.Select(o =>
                new Choice(o.Key, Columns((online && !Connected(o.Provider) ? "○ " : online && Matches(o).Any() ? "✓ " : "") + o.Provider.DisplayName,
                    o.Label, Number(o, "max_input_tokens")?.ToString("N0", CultureInfo.InvariantCulture) ?? "—",
                    Price(o), Price(o, "output_cost_per_token")), () => Detail(o), Keywords(o))),
                ["USD per million tokens   ·   ✓ Added   ·   — Unknown",
                 .. items.Any(o => online && !Connected(o.Provider)) ? new[] { "○ Not connected" } : [],
                 .. items.Any(o => o.Model.Warnings.Contains(EndpointPrices.Estimate)) ? new[] { "~ Highest published estimate per token category" } : [],
                 .. items.GroupBy(o => o.Alias, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
                    .Select(g => "Shared alias   " + g.Key)],
                $"[F2] Sort · {by}  [Enter] Details  [Esc] Back", () => order = (order + 1) % 4,
                Header: Columns("Provider", "Variant", "Context", "Input", "Output"));
        }, results: true);
    }

    private static string Field(string name) => ChangeText.Field(name);
    private static string Display(JsonElement value) => ChangeText.Display(value);

    private IEnumerable<string> OfferLines(Offering o)
    {
        var name = state.For(o.Provider).Primary;
        yield return o.Alias;
        yield return $"{o.Provider.DisplayName} · {o.Label}{ConnectionLabel(o.Provider)} · {Registered(o)} · {catalogs[o.Provider.Id].Label(settings)}";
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
                yield return (field == SupportedParameters.Field ? "Upstream OpenAI parameters" : Field(field)) + "   " + Display(Fact(o, field));
            foreach (var warning in o.Model.Warnings) yield return warning;
        }
    }

    private void Detail(Offering selected) => nav.Push(() =>
    {
        var o = offers.Any(o => o.Key == selected.Key) ? selected : null;
        if (o == null) return new("Offering unavailable", [], ["Refresh or choose another route."]);
        List<Choice> choices = [new("provider", "Provider", () => Provider(o.Provider.Id))];
        var existing = online ? Matches(o).ToArray() : [];
        if (existing.Length > 0)
            choices.Insert(0, new("manage", "Manage model", () =>
            {
                if (existing.Length == 1) Inspect(existing[0].Row.Id);
                else ListDeployments(o.Name.Title, b => Matches(o).Any(x => x.Row.Id == b.Row.Id));
            }));
        else if (!offline && !o.Model.Expired)
        {
            if (!settings.Configured) choices.Insert(0, new("setup", "Connect to LiteLLM", () => Setup(returnToOffering: true)));
            else if (state.For(o.Provider).Disconnected)
                choices.Insert(0, new("resume", "Resume provider", () =>
                    ReviewConnection(o.Provider, state.For(o.Provider).Primary, ConnectionAction.Resume, nav.Page)));
            else if (!state.Connected(o.Provider, credentials))
                choices.Insert(0, new("connect", $"Connect {o.Provider.DisplayName}", () => ConnectProvider(o.Provider)));
            else choices.Insert(0, new("add", "Preview adding model", () => Preview(new(ActionKind.Add, o.Route, o.Provider.Id))));
        }
        if ((o.Model.Weights ?? o.Model.BaseModel) is { } repo)
            choices.Add(new("hf", "Check Hugging Face reference", () => Run("Checking " + repo,
                ct => cache.Repository(repo, offline, ct), result => nav.Message("Repository", result.Label(settings),
                result.Data?.Id ?? "No verified reference", "Base   " + (result.Data?.Base ?? "unknown")))));
        choices.Insert(1, new("details", "Technical details", () => nav.Message("Technical details", OfferLines(o).ToArray())));
        return new(o.Name.Title, choices,
            [o.Alias, $"{Registered(o)} · {o.Route}",
             .. o.Model.Warnings.Where(w => w == EndpointPrices.Estimate || w.StartsWith("Pricing ")),
             .. o.Model.Expired ? new[] { "Expired · unavailable for registration" } : [],
             .. ModelSummary(field => (o.Model.Expired || o.Model.ConditionalPricing) && Metadata.BasePricing.Contains(field) ? default : Fact(o, field)),
             .. o.ConfirmIdentity ? new[] { "Check name · " + o.Evidence } : []],
            Hint: "[Enter] Open  [F5] Copy path  [Esc] Back", Copy: _ => CopyPath(existing.Length == 1 ? existing[0].Row.Alias : o.Alias),
            Crumb: o.Provider.DisplayName + (o.Variants.Length == 0 ? "" : " · " + o.Label));
    });
}
