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

internal sealed class DeploymentList(string label, Func<IEnumerable<Binding>> source, Action<string> inspect)
{
    private DeploymentOrder order;

    public View Content()
    {
        var choices = source().Select(binding =>
        {
            var row = binding.Row;
            var item = DeploymentItem.From(binding);
            return new Choice(row.Id, item.Title, () => inspect(row.Id),
                $"{item.Path} {item.Status} {binding.Status} {binding.Provider?.Id} {row.Model} {row.Id} {row.Credential}", Item: item);
        });
        var comparer = StringComparer.OrdinalIgnoreCase;
        var sorted = choices.OrderBy(c => order != DeploymentOrder.Status ? 0 :
                c.Item!.Alert ? 0 : c.Item.Status != "" ? 1 : 2)
            .ThenBy(c => order == DeploymentOrder.Status ? c.Item!.Status : "", comparer)
            .ThenBy(c => order == DeploymentOrder.ModelPath ? c.Item!.Path : c.Label, comparer)
            .ThenBy(c => c.Item!.Path, comparer).ThenBy(c => c.Id, StringComparer.Ordinal);
        string by = order switch
        {
            DeploymentOrder.DisplayName => "Display name",
            DeploymentOrder.ModelPath => "Model path",
            _ => "Status"
        };
        return new(label, sorted, Hint: $"F2 sort · {by}   Type to filter   Enter open   Esc back",
            Apply: () => order = order switch
            {
                DeploymentOrder.DisplayName => DeploymentOrder.ModelPath,
                DeploymentOrder.ModelPath => DeploymentOrder.Status,
                _ => DeploymentOrder.DisplayName
            }, DeploymentRows: true);
    }
}
