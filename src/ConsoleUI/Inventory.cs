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
            new("deployments", "Associated deployments", () => ListDeployments("Associated", b => b.Provider?.Id == id)),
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
            .. settings.Configured && !offline ? new[] { new Choice("sync", "Sync all configured models", () => PreviewSync(null)) } : [],
            new("all", "All visible deployments", () => ListDeployments("All visible", _ => true)),
            new("filter", "Filter deployments", DeploymentFilters),
            new("selected", "Sync selected models", () => SelectDeployments(false)),
            .. PendingCount > 0 ? new[] { new Choice("pending", $"Review pending actions   {PendingCount}", PendingActions) } : [],
            new("refresh", "Refresh inventory", () => Reload(start: true))
        ], [online ? $"{deployments.Count(b => b.Included)} of {deployments.Length} included in sync"
            : gatewayError ?? (offline ? "Offline" : "Connecting to LiteLLM"),
            $"Last sync   {state.LastSync?.ToString("u") ?? "never"}"]);

    private void DeploymentFilters() => nav.Push(() => new("Filter deployments",
        [
            new("excluded", $"Excluded from sync   {deployments.Count(b => b.Status == SyncStatus.Excluded)}",
                () => ListDeployments("Excluded", b => b.Status == SyncStatus.Excluded)),
            new("skipped", "Unsupported, paused or pending", () => ListDeployments("Skipped", b => !b.CanToggle)),
            new("blocked", "Blocked", () => ListDeployments("Blocked", b => b.Row.Blocked == true)),
            .. files.Providers.Values.Select(v => new Choice("provider/" + v.Definition.Id, v.Definition.DisplayName,
                () => ListDeployments(v.Definition.DisplayName, b => b.Provider?.Id == v.Definition.Id)))
        ]));

    private void ListDeployments(string label, Func<Binding, bool> filter)
    {
        nav.Push(() => new(label, deployments.Where(filter).Select(b => new Choice(b.Row.Id,
            $"{b.Status}   {(b.Row.Blocked == true ? "blocked   " : "")}{b.Row.Alias}",
            () => Inspect(b.Row.Id), $"{b.Provider?.Id} {b.Row.Model} {b.Row.Id} {b.Row.Credential} {Deployment.Text(b.Row.Info, Metadata.DisplayNameField)}"))), results: true);
    }

    private IEnumerable<string> DeploymentLines(Binding binding)
    {
        var row = binding.Row;
        yield return row.Id;
        yield return $"{binding.Status} · {binding.Reason}";
        yield return $"{row.Model} · {(row.Blocked == null ? "block status unknown" : row.Blocked == true ? "blocked" : "enabled")}";
        yield return $"Credential   {row.Credential ?? "no named credential"}";
        if (!row.CanRemove) yield return "Read-only · edit the source configuration to remove this entry.";
        if (binding.History is { } history)
        {
            yield return $"Last verified   {history.LastVerified?.ToString("u") ?? "never"}";
            yield return $"Missing confirmations   {history.Presence?.Absences ?? 0}   {history.Status}";
        }
        foreach (var field in Metadata.Fields.Keys)
        {
            var value = Changes.Current(row, field);
            if (Metadata.Present(value)) yield return Field(field) + "   " + Display(JsonSerializer.SerializeToElement(Metadata.SafeCurrent(field, value)));
        }
    }

    private void Inspect(string id) => nav.Push(() =>
    {
        var binding = deployments.SingleOrDefault(x => x.Row.Id == id);
        if (binding == null) return new("Deployment unavailable", [new("back", "Back", nav.Back)]);
        var row = binding.Row;
        List<Choice> choices = [];
        if (binding.Included)
            choices.Add(new("sync", "Sync this model", () => PreviewSync(new HashSet<string> { id })));
        if (binding.Status == SyncStatus.Review)
            choices.Add(new("pending", "Review pending actions", PendingActions));
        if (binding.CanToggle)
            choices.Add(new("toggle", binding.Included ? "Exclude from sync" : "Include in sync", () => ToggleSync(binding)));
        choices.Add(new("details", "Technical details", () => nav.Message("Technical details", DeploymentLines(binding).ToArray())));
        if (ManagementChoices(binding).Any()) choices.Add(new("manage", "Manage deployment", () => nav.Push(() =>
        {
            var current = deployments.SingleOrDefault(b => b.Row.Id == id);
            return current == null ? new("Deployment unavailable", [new("back", "Back", nav.Back)])
                : new("Manage deployment", ManagementChoices(current), [current.Row.Alias]);
        })));
        string status = row.Blocked switch { true => "Disabled", false => "Enabled", _ => "Availability unknown" };
        var info = new List<string> { $"{status} · {(binding.Included ? "Included in sync" : binding.Status)}" };
        if (!binding.Included) info.Add(binding.Reason);
        if (binding.History?.Presence?.Absences > 0) info.Add($"Missing confirmations   {binding.History.Presence.Absences}");
        if (!row.CanRemove) info.Add("Read-only · remove at the configuration source.");
        return new(row.Alias, choices, info, Crumb: Deployment.Text(row.Info, Metadata.DisplayNameField) ?? row.Alias);
    });

    private IEnumerable<Choice> ManagementChoices(Binding b)
    {
        var id = b.Row.Id;
        if (b.Included) yield return new("name", "Review name and alias", () => Preview(new(ActionKind.Rename, id)));
        if (b.CanToggle && b.Row.Blocked is bool blocked)
            yield return new("block", blocked ? "Enable" : "Disable", () =>
                Preview(new(blocked ? ActionKind.Enable : ActionKind.Disable, id)));
        if (b.Provider is { } p) yield return new("provider", "Open provider", () => Provider(p.Id));
        if (b.Row.CanRemove && !state.Pending.ContainsKey(id))
            yield return new("remove", "Remove this deployment", () => Preview(new(ActionKind.Remove, id)));
    }

    private void ToggleSync(Binding binding)
    {
        var manager = Management();
        bool include = !binding.Included;
        Run("Checking deployment and saving preference", async ct =>
        {
            await manager.SetSync(binding, include, ct);
            return include;
        }, enabled =>
        {
            Reload();
            var routes = new Routes(files, state);
            deployments = deployments.Select(b => routes.Bind(b.Row)).ToArray();
            nav.Notice = enabled ? "Included in the next sync" : "Excluded from sync · LiteLLM unchanged";
        });
    }
}
