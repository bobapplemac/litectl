namespace Litectl.ConsoleUI;

internal enum DeploymentOrder { DisplayName, ModelPath, Status }

internal sealed record DeploymentItem(string Title, string Path, string Status, bool Alert, bool Included)
{
    internal static string BlockReason(Binding binding) => binding.History switch
    {
        { OutageBlockedAt: not null, MissingScope: not null } => "Missing",
        { OutageBlockedAt: not null } => "Outage",
        { AutoBlocked: true } => "Expired",
        _ => "Disabled"
    };

    public static DeploymentItem From(Binding binding)
    {
        var row = binding.Row;
        var title = Deployment.Text(row.Info, Metadata.DisplayNameField);
        var status = binding.Included ? "" : binding.Status.ToString();
        if (row.Blocked == true) status = status == "" ? BlockReason(binding) : "Disabled · " + status;
        return new(string.IsNullOrWhiteSpace(title) ? "(no display name)" : title, row.Alias, status,
            row.Blocked == true || binding.Status is SyncStatus.Review or SyncStatus.Unsupported, binding.Included);
    }
}

internal sealed class DeploymentList(Navigation nav, string label, Func<IEnumerable<Binding>> source,
    Action<string> inspect, Action<IReadOnlySet<string>> preview,
    DeploymentOrder initialOrder = DeploymentOrder.DisplayName, string initialFilter = "all",
    Action<DeploymentOrder, string>? remember = null, Action<string>? copy = null)
{
    private DeploymentOrder order = initialOrder;

    private string filter = initialFilter;
    private string? title;
    private HashSet<string>? selected;

    public string SortLabel => order switch
    {
        DeploymentOrder.DisplayName => "Display name",
        DeploymentOrder.ModelPath => "Model path",
        _ => "Status"
    };

    public void Sort()
    {
        order = (DeploymentOrder)(((int)order + 1) % 3);
        remember?.Invoke(order, filter);
    }

    private static bool Match(string id, Binding binding) => id switch
    {
        "included" => binding.Included,
        "excluded" => binding.Status == SyncStatus.Excluded,
        "skipped" => !binding.CanToggle,
        "blocked" => binding.Row.Blocked == true,
        _ => id == "all" || id == "provider/" + binding.Provider?.Id
    };

    public void Filters()
    {
        var rows = source().ToArray();
        Choice Option(string id, string name) =>
            new(id, $"{name}   {rows.Count(b => Match(id, b))}", () =>
            {
                filter = id;
                remember?.Invoke(order, filter);
                title = id == "all" ? label : label == "All models" ? name : $"{label} · {name}";
                nav.Back();
                nav.Page.Index = nav.Page.Top = 0;
            });
        nav.Push(() => new("Filter models",
        [
            Option("all", "All models"),
            Option("included", "Included in sync"),
            Option("excluded", "Excluded from sync"),
            Option("skipped", "Unsupported, paused or pending"),
            Option("blocked", "Disabled"),
            .. rows.Select(b => b.Provider).OfType<ProviderDefinition>().DistinctBy(p => p.Id)
                .OrderBy(p => p.DisplayName).Select(p => Option("provider/" + p.Id, p.DisplayName))
        ]));
    }

    public void ToggleMode() => selected = selected == null ? [] : null;

    private void Open(Binding binding)
    {
        string id = binding.Row.Id;
        if (selected == null) inspect(id);
        else if (!binding.Included) nav.Notice = "Only models included in sync can be selected";
        else if (!selected.Remove(id)) selected.Add(id);
    }

    private void Review()
    {
        if (selected == null || selected.Count == 0) { nav.Notice = "Select one or more models"; return; }
        preview(new HashSet<string>(selected));
    }

    public View Content()
    {
        var rows = source().ToArray();
        selected?.IntersectWith(rows.Where(b => b.Included).Select(b => b.Row.Id));
        var choices = rows.Where(b => Match(filter, b)).Select(binding =>
        {
            var row = binding.Row;
            var item = DeploymentItem.From(binding);
            return new Choice(row.Id, item.Title, () => Open(binding),
                $"{item.Path} {item.Status} {binding.Status} {binding.Provider?.Id} {row.Model} {row.Id} {row.Credential}", Item: item);
        });
        var comparer = StringComparer.OrdinalIgnoreCase;
        var sorted = choices.OrderBy(c => order != DeploymentOrder.Status ? 0 :
                c.Item!.Alert ? 0 : c.Item.Status != "" ? 1 : 2)
            .ThenBy(c => order == DeploymentOrder.Status ? c.Item!.Status : "", comparer)
            .ThenBy(c => order == DeploymentOrder.ModelPath ? c.Item!.Path : c.Label, comparer)
            .ThenBy(c => c.Item!.Path, comparer).ThenBy(c => c.Id, StringComparer.Ordinal);
        string current = title ?? filter switch
        {
            "all" => label,
            "included" => "Included in sync",
            "excluded" => "Excluded from sync",
            "skipped" => "Unsupported, paused or pending",
            "blocked" => "Disabled",
            _ => rows.FirstOrDefault(b => Match(filter, b))?.Provider?.DisplayName ?? filter.Replace("provider/", "")
        };
        return new(current, sorted, Hint: selected == null
            ? "[F2] Sort  [F3] Filter  [F4] Select  [F5] Copy path  [Enter] Details  [Esc] Back"
            : "[Space] Toggle [Ctrl+A] All [F3] Filter [Enter] Preview [Esc] Back",
            Apply: Review, List: this, Selected: selected, Copy: c =>
            {
                if (c?.Item is { } item) copy?.Invoke(item.Path);
            });
    }
}
