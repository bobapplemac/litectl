namespace Litectl.ConsoleUI;

internal enum DeploymentOrder { DisplayName, ModelPath, Status }

internal sealed record DeploymentItem(string Title, string Path, string Status, bool Alert, bool Included)
{
    public static DeploymentItem From(Binding binding)
    {
        var row = binding.Row;
        var title = Deployment.Text(row.Info, Metadata.DisplayNameField);
        var status = binding.Included ? "" : binding.Status.ToString();
        if (row.Blocked == true) status = status == "" ? "Disabled" : "Disabled · " + status;
        return new(string.IsNullOrWhiteSpace(title) ? "(no display name)" : title, row.Alias, status,
            row.Blocked == true || binding.Status is SyncStatus.Review or SyncStatus.Unsupported, binding.Included);
    }
}

internal sealed class DeploymentList(Navigation nav, string label, Func<IEnumerable<Binding>> source,
    Action<string> inspect, Action<IReadOnlySet<string>> preview)
{
    private DeploymentOrder order;

    private Func<Binding, bool> filter = _ => true;
    private string? title;
    private HashSet<string>? selected;

    public string SortLabel => order switch
    {
        DeploymentOrder.DisplayName => "Display name",
        DeploymentOrder.ModelPath => "Model path",
        _ => "Status"
    };

    public void Sort() => order = order switch
    {
        DeploymentOrder.DisplayName => DeploymentOrder.ModelPath,
        DeploymentOrder.ModelPath => DeploymentOrder.Status,
        _ => DeploymentOrder.DisplayName
    };

    public void Filters()
    {
        var rows = source().ToArray();
        Choice Option(string id, string name, Func<Binding, bool> match) =>
            new(id, $"{name}   {rows.Count(match)}", () =>
            {
                filter = match;
                title = id == "all" ? label : label == "All models" ? name : $"{label} · {name}";
                nav.Back();
                nav.Page.Index = nav.Page.Top = 0;
            });
        nav.Push(() => new("Filter models",
        [
            Option("all", "All models", _ => true),
            Option("included", "Included in sync", b => b.Included),
            Option("excluded", "Excluded from sync", b => b.Status == SyncStatus.Excluded),
            Option("skipped", "Unsupported, paused or pending", b => !b.CanToggle),
            Option("blocked", "Disabled", b => b.Row.Blocked == true),
            .. rows.Select(b => b.Provider).OfType<ProviderDefinition>().DistinctBy(p => p.Id)
                .OrderBy(p => p.DisplayName).Select(p => Option("provider/" + p.Id, p.DisplayName, b => b.Provider?.Id == p.Id))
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
        var choices = rows.Where(filter).Select(binding =>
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
        return new(title ?? label, sorted, Hint: selected == null
            ? "[F2] Sort  [F3] Filter  [F4] Select  [Enter] Details  [Esc] Back"
            : "[Space] Toggle [Ctrl+A] All [F3] Filter [Enter] Preview [Esc] Back",
            Apply: Review, List: this, Selected: selected);
    }
}
