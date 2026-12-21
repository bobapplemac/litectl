using System.Text.Json;

namespace Litectl.ConsoleUI;

internal sealed partial class Tui
{
    private View Providers() => new("Providers", [
        .. files.Providers.Values.Select(v =>
        {
            var p = v.Definition;
            var link = state.For(p);
            string connection = !p.Enabled ? "Disabled" : link.Disconnected ? "Disconnected" : credentials.Status(link.Primary).ToString();
            int count = deployments.Count(x => x.Provider?.Id == p.Id);
            return new Choice(p.Id, $"{p.DisplayName}   {connection}   {link.Primary}   {count} deployments   {catalogs.GetValueOrDefault(p.Id)?.Label(settings)}",
                () => Provider(p.Id));
        }),
        new("read", "Rediscover providers and deployments", () => Reload(start: true))
    ], [$"Credential listing   {credentials.Listing} · verified names do not prove inference access", .. files.Errors]);

    private void Provider(string id) => nav.Push(() =>
    {
        if (!files.Providers.TryGetValue(id, out var manifest))
            return new("Provider unavailable", [new("back", "Back", nav.Back)], files.Errors);
        var p = manifest.Definition;
        var link = state.For(p);
        var list = new List<Choice>
        {
            new("browse", "Browse catalog", () => Search(provider: id)),
            new("deployments", "Associated deployments", () => ListDeployments(b => b.Provider?.Id == id)),
            new("refresh", "Refresh catalog", () => Refresh(id))
        };
        if (!settings.Configured) list.Add(new("setup", "Connect to LiteLLM", Setup));
        else if (p.Enabled && !offline)
        {
            list.Insert(0, new("connect", link.Disconnected ? "Reconnect" : "Connect or associate a credential", () => ConnectionMenu(p)));
            list.Add(new("validate", "Validate name and review dependencies", () =>
                ReviewConnection(p, link.Primary, ConnectionAction.Inspect, nav.Page)));
            if (state.Connected(p, credentials))
                list.Add(new("replace", "Update provider API key", () =>
                    ReviewConnection(p, link.Primary, ConnectionAction.Replace, nav.Page)));
            if (!link.Disconnected)
                list.Add(new("disconnect", "Disconnect", () =>
                    ReviewConnection(p, link.Primary, ConnectionAction.Disconnect, nav.Page)));
        }
        return new(p.DisplayName, list,
            [
                $"{p.LiteLlm.Adapter}   {p.LiteLlm.ApiBase}",
                $"Catalog   {catalogs.GetValueOrDefault(id)?.Label(settings) ?? "disabled"}",
                $"Primary   {link.Primary} · {(link.Disconnected ? "disconnected" : credentials.Status(link.Primary))}",
                .. link.Alternatives.Select(a => $"Alternative   {a} · {credentials.Status(a)}"),
                "Only LiteLLM stores your provider key."
            ]);
    });

    private View Deployments() => new("Deployments",
        [
            new("all", "All visible deployments", () => ListDeployments(_ => true)),
            .. Enum.GetValues<Ownership>().Select(o => new Choice("status-" + o, $"{o}   {deployments.Count(b => b.Ownership == o)}",
                () => ListDeployments(b => b.Ownership == o))),
            new("blocked", "Blocked", () => ListDeployments(b => b.Row.Blocked == true)),
            new("provider", "Filter by provider", () => nav.Push(() => new("Deployment providers",
                files.Providers.Keys.Select(id => new Choice(id, id, () => ListDeployments(b => b.Provider?.Id == id)))))),
            new("adopt", "Select deployments to adopt", () => SelectDeployments(true)),
            new("sync", "Preview sync", () => nav.Push(() => new("Sync scope",
                [new("all", "All managed", () => PreviewSync(null)), new("selected", "Select deployments", () => SelectDeployments(false))]))),
            new("pending", $"Review pending actions   {state.Pending.Count}", PendingActions),
            new("refresh", "Refresh inventory", () => Reload(start: true))
        ], [online ? $"{deployments.Length} visible · discovery never adopts"
            : gatewayError ?? (offline ? "Offline" : "Waiting for a LiteLLM connection")]);

    private void ListDeployments(Func<Binding, bool> filter)
    {
        nav.Push(() => new("Deployments", deployments.Where(filter).Select(b => new Choice(b.Row.Id,
            $"{b.Row.Alias}   {b.Ownership}   {(b.Row.Blocked == true ? "blocked" : "")}",
            () => Inspect(b.Row.Id), $"{b.Provider?.Id} {b.Row.Model} {b.Row.Id} {b.Row.Credential}"))), results: true);
    }

    private IEnumerable<string> DeploymentLines(Binding binding)
    {
        var row = binding.Row;
        yield return row.Id;
        yield return $"{binding.Ownership} · {binding.Reason}";
        yield return $"{row.Model} · {(row.Blocked == null ? "block status unknown" : row.Blocked == true ? "blocked" : "enabled")}";
        yield return $"Credential   {row.Credential ?? "no named credential"}";
        if (binding.Owner is { } owner)
        {
            yield return $"Last verified   {owner.LastVerified?.ToString("u") ?? "never"}";
            yield return $"Missing confirmations   {owner.Presence?.Absences ?? 0}   {owner.Status}";
        }
        foreach (var field in Metadata.Fields.Keys)
        {
            var value = Changes.Current(row, field);
            if (Metadata.Present(value)) yield return Field(field) + "   " + JsonSerializer.Serialize(Metadata.SafeCurrent(field, value));
        }
    }

    private void Inspect(string id) => nav.Push(() =>
    {
        var binding = deployments.SingleOrDefault(x => x.Row.Id == id);
        if (binding == null) return new("Deployment unavailable", [new("back", "Back", nav.Back)]);
        var choices = new List<Choice>();
        if (binding.Ownership == Ownership.Unmanaged)
            choices.Add(new("adopt", "Preview adoption", () => Preview(new(ActionKind.Adopt, id))));
        if (binding.Ownership == Ownership.Managed)
        {
            choices.Add(new("sync", "Preview differences and sync", () => PreviewSync(new HashSet<string> { id })));
            choices.Add(new("name", "Review canonical name and alias", () => Preview(new(ActionKind.Rename, id))));
            if (binding.Row.Blocked is bool blocked)
                choices.Add(new("block", blocked ? "Enable" : "Disable", () =>
                    Preview(new(blocked ? ActionKind.Enable : ActionKind.Disable, id))));
            choices.Add(new("release", "Release management", () => Preview(new(ActionKind.Release, id))));
            choices.Add(new("remove", "Remove this deployment", () => Preview(new(ActionKind.Remove, id))));
        }
        if (binding.Provider is { } p) choices.Add(new("provider", "Open provider", () => Provider(p.Id)));
        choices.Add(new("back", "Back", nav.Back));
        return new(binding.Row.Alias, choices, DeploymentLines(binding));
    });
}
