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
        ], [online ? $"{count} connected · {deployments.Count(b => b.Provider != null)} models"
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
        if (p.Enabled) list.Add(new("browse", "Browse catalog", () => Search(provider: id)));
        if (rows.Length > 0 || connected)
            list.Add(new("models", "View models", () => ListDeployments(p.DisplayName, b => b.Provider?.Id == id)));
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
            [$"Credential   {link.Primary}", $"Used by   {deployments.Count(b => b.Row.Credential == link.Primary)} visible models"]);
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

    private void ListDeployments(string label, Func<Binding, bool> filter)
    {
        bool global = label == "All models";
        var list = new DeploymentList(nav, label, () => deployments.Where(filter), Inspect, ids => PreviewSync(ids),
            modelOrder, global ? modelFilter : "all", (order, selected) =>
            {
                modelOrder = order;
                if (global) modelFilter = selected;
            }, CopyPath);
        nav.Push(list.Content, results: true);
    }

    private IEnumerable<string> DeploymentLines(Binding binding)
    {
        var row = binding.Row;
        yield return $"Deployment ID   {row.Id}";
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
        if (binding == null) return new("Model unavailable", []);
        var row = binding.Row;
        List<Choice> choices = [];
        if (binding.Included)
            choices.Add(new("sync", "Sync this model", () => PreviewSync(new HashSet<string> { id })));
        if (binding.Status == SyncStatus.Review)
            choices.Add(new("pending", "Review pending actions", PendingActions));
        if (binding.CanToggle)
            choices.Add(new("toggle", binding.Included ? "Exclude from sync" : "Include in sync", () => ToggleSync(binding)));
        choices.Add(new("details", "Technical details", () => nav.Message("Technical details", DeploymentLines(binding).ToArray())));
        if (ManagementChoices(binding).Any()) choices.Add(new("manage", "Manage model", () => nav.Push(() =>
        {
            var current = deployments.SingleOrDefault(b => b.Row.Id == id);
            return current == null ? new("Model unavailable", [])
                : new("Manage model", ManagementChoices(current).Where(c => c.Id != "keep"), [current.Row.Alias]);
        })));
        string status = row.Blocked switch { true => DeploymentItem.BlockReason(binding), false => "Enabled", _ => "Availability unknown" };
        var info = new List<string> { $"{status} · {(binding.Included ? "Included in sync" : binding.Status)}" };
        if (!binding.Included) info.Add(binding.Reason);
        else if (row.Blocked == true && binding.History?.OutageBlockedAt != null)
        {
            var reason = $"Blocked {Age(binding.History.OutageBlockedAt)}";
            info.Add(reason + ((binding.Provider!.Sync.AutoDisableMissingModels ?? settings.AutoDisable)
                ? " · sync will enable on recovery. Choose Manage model → Keep disabled to opt out."
                : " · automatic recovery is off."));
        }
        if (binding.Included && row.Blocked == true && binding.History?.OutageBlockedAt != null)
        {
            choices[0] = new("sync", "Check availability and preview sync", () => PreviewSync(new HashSet<string> { id }));
            choices.Insert(1, ManagementChoices(binding).Single(c => c.Id == "keep"));
        }
        else if (binding.Included && row.Blocked == true && binding.History?.AutoBlocked == true)
            info.Add("Expired or retired · no automatic recovery.");
        if (binding.History?.Presence?.Absences > 0) info.Add($"Missing confirmations   {binding.History.Presence.Absences}");
        if (!row.CanRemove) info.Add("Read-only · remove at the configuration source.");
        info.Add("Upstream    " + row.Model);
        info.AddRange(ModelSummary(field => Changes.Current(row, field)));
        if (binding.Provider?.Diagnostics is { EndpointPricing: not null } or { TokenUnitsPath: not null })
            info.Add("Sync uses estimated token prices. Check the provider for actual charges.");
        if (binding.History?.LastVerified is { } verified) info.Add("Verified    " + Age(verified));
        return new(row.Alias, choices, info, Hint: "[Enter] Open  [F5] Copy path  [Esc] Back", Copy: _ => CopyPath(row.Alias), Crumb: Deployment.Text(row.Info, Metadata.DisplayNameField) ?? row.Alias);
    });

    private IEnumerable<Choice> ManagementChoices(Binding b)
    {
        var id = b.Row.Id;
        if (b.Included) yield return new("name", "Review name and alias", () => Preview(new(ActionKind.Rename, id)));
        if (b.CanToggle && b.Row.Blocked is bool blocked)
            yield return new("block", blocked ? "Enable" : "Disable", () =>
                Preview(new(blocked ? ActionKind.Enable : ActionKind.Disable, id)));
        if (b.Included && b.Row.Blocked == true && b.History?.OutageBlockedAt != null)
            yield return new("keep", "Keep disabled", () => nav.Confirm("Keep disabled?",
                [b.Row.Alias, "This model will stay disabled after recovery until you enable it manually."],
                "Keep disabled", () => KeepDisabled(b)));
        if (b.Provider is { } p) yield return new("provider", "Open provider", () => Provider(p.Id));
        if (b.Row.CanRemove && !state.Pending.ContainsKey(id))
            yield return new("remove", "Remove model", () => Preview(new(ActionKind.Remove, id)));
    }

    private void KeepDisabled(Binding binding)
    {
        var manager = Management();
        Run("Checking automatic block", async ct =>
        {
            await manager.KeepDisabled(binding, ct);
            return true;
        }, _ =>
        {
            Reload();
            var routes = new Routes(files, state);
            deployments = deployments.Select(b => routes.Bind(b.Row)).ToArray();
            nav.Notice = "Kept disabled · enable manually";
        });
    }

    private void ToggleSync(Binding binding)
    {
        var manager = Management();
        bool include = !binding.Included;
        Run("Checking model and saving preference", async ct =>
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
