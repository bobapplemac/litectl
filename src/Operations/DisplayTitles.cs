namespace Litectl;

// Count proposed titles together, including rows outside a selected sync as read-only context.
// Never write the provider suffix into a canonical identity or a routing ID.
internal sealed class DisplayTitles
{
    private readonly HashSet<string>? duplicates;

    public DisplayTitles(Settings settings, IEnumerable<Binding> inventory, IEnumerable<(string Id, string Title)> proposed)
    {
        if (settings.ProviderSuffix == "always") return;
        Dictionary<string, string> titles = [];
        foreach (var binding in inventory)
        {
            var row = binding.Row;
            var title = Deployment.Text(row.Info, Metadata.DisplayNameField);
            if (string.IsNullOrWhiteSpace(title)) continue;
            titles[row.Id] = binding.Provider == null ? title : BaseTitle(title, binding.Provider);
        }
        foreach (var (id, title) in proposed) titles[id] = title;
        duplicates = titles.Values.GroupBy(t => t.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public static string BaseTitle(string title, ProviderDefinition provider)
    {
        string suffix = " · " + provider.DisplayName;
        return title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? title[..^suffix.Length] : title;
    }

    public string Format(string title, ProviderDefinition provider)
    {
        var plain = BaseTitle(title, provider);
        return duplicates == null || duplicates.Contains(plain.Trim()) ? plain + " · " + provider.DisplayName : plain;
    }
}
