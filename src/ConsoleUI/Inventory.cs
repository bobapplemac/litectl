using System.Text.Json;

namespace Litectl.ConsoleUI;

internal sealed partial class Tui
{
    private string ProviderStatus(ProviderDefinition p)
    {
        var link = state.For(p);
        if (!p.Enabled) return "Disabled";
        if (link.Disconnected) return state.Pending.Values.Any(a => a.Provider == p.Id) || deployments.Any(b => b.Provider?.Id == p.Id && b.Row.Blocked == false)
            ? "Pause incomplete" : "Paused";
        if (offline) return "Offline";
        if (!settings.Configured) return "Not connected";
        if (catalogs.GetValueOrDefault(p.Id)?.Error != null || gatewayError != null) return "Needs attention";
        return credentials.Status(link.Primary) switch
        {
            Access.Verified => "Connected",
            Access.Missing => "Not connected",
            Access.Untested when loading > 0 => "Checking",
            _ => "Needs attention"
        };
    }

    private View Providers()
    {
        var providers = files.Providers.Values.Select(v => v.Definition).ToArray();
        int count = providers.Count(p => p.Enabled && state.Connected(p, credentials));
        return new("Providers", [
            .. providers.Select(p =>
            {
                int models = deployments.Count(x => x.Provider?.Id == p.Id);
                var status = ProviderStatus(p);
                string quantity = online ? $"{models,3} {(models == 1 ? "model" : "models")}" : "";
                return new Choice(p.Id, $"{p.DisplayName,-18} {status,-17} {quantity}", () => Provider(p.Id),
                    state.For(p).Primary, Warning: status is "Needs attention" or "Pause incomplete");
            }),
            .. offline ? Array.Empty<Choice>() : [new("read", "Refresh", () => Reload(start: true))]
        ], [online ? $"{count} connected · {deployments.Count(b => b.Provider != null)} deployments"
            : offline ? "Offline · cached catalogs" : gatewayError ?? (settings.Configured ? "Checking LiteLLM" : "No gateway configured"),
            .. files.Errors]);
    }

    private void Provider(string id) => nav.Push(() =>
    {
        if (!files.Providers.TryGetValue(id, out var manifest)) return new("Provider unavailable", [], files.Errors);
        var p = manifest.Definition;
        var link = state.For(p);
        var catalog = catalogs.GetValueOrDefault(id);
        var rows = deployments.Where(b => b.Provider?.Id == id).ToArray();
        bool active = p.Enabled && !offline && settings.Configured;
        bool connected = state.Connected(p, credentials);
        var list = new List<Choice>();
        if (!settings.Configured) list.Add(new("setup", "Connect to LiteLLM", Setup));
        else if (active && link.Disconnected)
            list.Add(new("resume", "Resume provider", () => ReviewConnection(p, link.Primary, ConnectionAction.Resume, nav.Page)));
        else if (active && !connected)
            list.Add(new("connect", "Connect provider", () => ConnectionMenu(p)));
        if (p.Enabled) list.Add(new("browse", "Browse models", () => Search(provider: id)));
        if (rows.Length > 0 || connected)
            list.Add(new("deployments", "View deployments", () => ListDeployments(p.DisplayName, b => b.Provider?.Id == id)));
        if (active && !link.Disconnected && (connected || rows.Any(b => b.Included)))
            list.Add(new("sync", "Sync this provider", () => PreviewSync(null, id)));
        if (active && (connected || link.Disconnected || rows.Length > 0))
            list.Add(new("manage", "Manage connection", () => ManageConnection(p)));
        else list.Add(new("details", "Technical details", () => ProviderDetails(p)));
        if (p.Enabled && !offline) list.Add(new("refresh", "Refresh catalog", () => Refresh(id)));
        List<string> info = [ProviderStatus(p) + (online ? $" · {rows.Length} deployed" : "")];
        if (catalog != null) info.Add((catalog.Data == null ? "" : $"{catalog.Data.Models.Count} in catalog · ") + (catalog.Error != null || catalog.Stale(settings) ? catalog.Label(settings) : "Updated " + Age(catalog.Fetched)));
        if (link.Disconnected && rows.Any(b => b.Row.Blocked == false))
            info.Add("Some models are serving. Open Manage connection to finish pausing.");
        if (active && credentials.Status(link.Primary) is Access.Denied or Access.Ambiguous or Access.Failed)
            info.Add("Check credential access in Technical details before changing keys.");
        return new(p.DisplayName, list, info);
    });

    private void ManageConnection(ProviderDefinition p) => nav.Push(() =>
    {
        var link = state.For(p);
        var rows = deployments.Where(b => b.Provider?.Id == p.Id);
        List<Choice> choices = [];
        if (!offline && state.Connected(p, credentials))
            choices.Add(new("replace", "Update API key", () => ReviewConnection(p, link.Primary, ConnectionAction.Replace, nav.Page)));
        if (!offline && !link.Disconnected)
            choices.Add(new("change", "Change credential", () => ConnectionMenu(p)));
        choices.Add(new("details", "Technical details", () => ProviderDetails(p)));
        if (!offline && (!link.Disconnected || rows.Any(b => b.Row.Blocked == false)))
            choices.Add(new("pause", link.Disconnected ? "Finish pausing models" : "Pause provider",
                () => ReviewConnection(p, link.Primary, ConnectionAction.Pause, nav.Page)));
        return new("Manage connection", choices,
            [$"Credential   {link.Primary}", $"Used by   {deployments.Count(b => b.Row.Credential == link.Primary)} visible deployments"]);
    });

    private void ProviderDetails(ProviderDefinition p) => nav.Push(() =>
    {
        var link = state.For(p);
        return new("Technical details",
            offline || !settings.Configured || !p.Enabled ? [] : link.All().Distinct().Select(name =>
                new Choice(name, "Check dependencies   " + name, () => ReviewConnection(p, name, ConnectionAction.Inspect, nav.Page))),
            [$"Catalog checked   {catalogs.GetValueOrDefault(p.Id)?.Fetched?.ToString("u") ?? "never"}",
             $"Adapter   {p.LiteLlm.Adapter}", $"API base   {p.LiteLlm.ApiBase}", $"Credential listing   {credentials.Listing}",
             $"Primary   {link.Primary} · {credentials.Status(link.Primary)}",
             .. link.Alternatives.Select(a => $"Alternative   {a} · {credentials.Status(a)}"),
             "Connected means LiteLLM can see the credential. Inference has not been tested."]);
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
            $"Last sync   {Age(state.LastSync)}"]);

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
        if (binding == null) return new("Deployment unavailable", []);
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
            return current == null ? new("Deployment unavailable", [])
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
