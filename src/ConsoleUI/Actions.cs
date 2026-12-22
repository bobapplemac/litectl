using System.Text.Json;

namespace Litectl.ConsoleUI;

internal sealed partial class Tui
{
    private Manager Management()
    {
        if (stateError != null) throw new ConfigurationError(stateError);
        if (offline) throw new ConfigurationError("Go online in Settings before managing deployments.");
        if (!settings.Configured) throw new ConfigurationError("Connect to LiteLLM in Settings before continuing.");
        return new(settings, api);
    }

    internal static IEnumerable<string> Differences(IEnumerable<FieldChange> fields)
    {
        foreach (var field in fields)
        {
            string before = field.Before == null ? "unset" : Display(JsonSerializer.SerializeToElement(field.Before));
            string prefix = field.Billing ? "Billing · " : "";
            yield return $"{prefix}{Field(field.Field)}   {before} -> {Display(field.After)}";
        }
    }

    private static IEnumerable<string> PlanLines(Plan plan)
    {
        yield return $"ID   {plan.Id}";
        yield return $"Alias   {plan.Row.Alias}" + (plan.Row.Alias == plan.Alias ? "" : " -> " + plan.Alias);
        yield return $"Route   {plan.Row.Model}";
        yield return $"Credential   {plan.Row.Credential ?? "no named credential"} · retained";
        if (plan.Kind == ActionKind.Rename)
            yield return "Renaming may break client references. Future sync restores known values over manual edits.";
        if (plan.Kind == ActionKind.Remove)
        {
            yield return "Permanently delete only this deployment from LiteLLM.";
            if (Deployment.Text(plan.Row.Info, "team_id") is { } team)
                yield return $"Team   {team} · removing the last route can affect team and project access.";
            if (Deployment.Text(plan.Row.Info, "team_public_model_name") is { } teamAlias)
                yield return $"Team alias   {teamAlias}";
            if (Deployment.Boolean(plan.Row.Info, "member_auto_router") == true)
                yield return "Removing this router can affect its dependent clients.";
        }
        if (plan.Kind == ActionKind.Enable) yield return "Reset missing history. Require renewed exact presence.";
        if (plan.Kind == ActionKind.Disable) yield return "Stop serving this deployment. It will stay blocked until manually enabled.";
        foreach (var sibling in plan.Siblings) yield return $"Sibling retained   {sibling.Id} · {sibling.Model}";
        if (plan.Offer is { } offer)
        {
            yield return "Display   " + plan.Changes.Desired[Metadata.DisplayNameField].GetString();
            yield return $"{(offer.ConfirmIdentity ? "Review identity" : "Identity")}   {offer.Evidence}";
            if (offer.Suggested != null) yield return $"Latest candidate   {offer.Suggested.Id} · {offer.Suggested.Title}";
            foreach (var note in plan.Changes.Notes) yield return note;
            foreach (var line in Differences(plan.Changes.Delta)) yield return line;
            var omitted = Metadata.Fields.Keys.Except(plan.Changes.Desired.Keys).Select(Field);
            yield return "Unknown or preserved   " + string.Join(", ", omitted);
        }
    }

    private static IEnumerable<string> OutcomeLines(Outcome item)
    {
        yield return $"{(item.Success ? "OK" : "Failed")}   {item.Provider}   {item.Target}";
        if (item.Alias != null) yield return item.Alias;
        yield return item.Result;
        foreach (var line in Differences(item.Changes ?? [])) yield return line;
        foreach (var note in item.Notes ?? []) yield return note;
    }

    internal static string[] SyncLines(Outcome[] rows)
    {
        var lines = new List<string> {
            $"{rows.Length} checked · {rows.Count(r => r.Changes?.Length > 0)} with field changes · {rows.Count(r => !r.Success)} failed"
        };
        foreach (var row in rows.OrderBy(r => r.Success))
        {
            if (row.Success && row.Result == "unchanged · Present" && row.Changes?.Length == 0 && row.Absences == 0) continue;
            lines.Add($"{row.Alias ?? row.Target}   {row.Result}");
            lines.AddRange(Differences(row.Changes ?? []));
        }
        foreach (var group in rows.SelectMany(r => (r.Notes ?? []).Select(note => (note, model: r.Alias ?? r.Target)))
            .GroupBy(item => item.note))
        {
            lines.Add(group.Key);
            lines.Add("  " + string.Join(", ", group.Select(item => item.model)));
        }
        return lines.ToArray();
    }

    private void Finished(Outcome[] results)
    {
        Reload();
        if (results is [{ Success: true } single])
        {
            nav.Notice = single.Result;
            return;
        }
        nav.Message($"{results.Count(r => r.Success)} succeeded · {results.Count(r => !r.Success)} failed",
            results.SelectMany(OutcomeLines).ToArray());
    }

    private void FailedWrite(Exception error)
    {
        Reload();
        nav.Message("Action incomplete", Problems.Describe(error), "Review pending actions in Deployments before retrying.");
    }

    private void Preview(Intent intent)
    {
        var manager = Management();
        Run($"Checking {intent.Provider ?? intent.Target}", ct => manager.Preview([intent], ct), items =>
        {
            var preview = items.Single();
            if (preview.ExistingId is { } existing)
            {
                Reload();
                nav.Push(() => new("Route already registered",
                    [new("open", "Review existing deployment", () => Inspect(existing))],
                    [preview.Problem!, existing]));
                return;
            }
            if (preview.Collision is { } conflict)
            {
                nav.Push(() => new("Alias already in use",
                    [new("edit", "Change this model ID", () => nav.Ask("New lab/model", conflict.Id, id =>
                    {
                        var corrected = id.Trim().ToLowerInvariant();
                        if (!ModelName.Valid(corrected, conflict.Title)) throw new ConfigurationError("Use lowercase lab/model.");
                        nav.Back();
                        Preview(preview.Intent with { Name = conflict with { Id = corrected } });
                    })), new("cancel", "Cancel", nav.Back)], [preview.Problem!,
                        .. settings.IncludeLab ? Array.Empty<string>() : ["Lab names are hidden. Change the model component or include the lab under Settings > Naming."]]));
                return;
            }
            if (preview.Plan is not { } plan)
            {
                nav.Message("Cannot apply", preview.Problem!);
                return;
            }
            var parent = nav.Page;
            if (plan.Offer is not { } offer) { Approve([plan], parent); return; }
            void Revise(ModelName name)
            {
                if (!ModelName.Valid(name.Id, name.Title)) throw new ConfigurationError("Use lowercase lab/model and a nonempty display title.");
                nav.PopTo(parent);
                Preview(plan.Intent with { Name = name });
            }
            void Edited(string id, string title)
            {
                var next = new ModelName(id.Trim().ToLowerInvariant(), title.Trim(), true);
                if (!ModelName.Valid(next.Id, next.Title)) throw new ConfigurationError("Use lowercase lab/model and a display title.");
                var lab = next.Id.Split('/')[0];
                if (lab == offer.Lab || offer.SourceLab == lab || state.LabMappings.ContainsKey(lab)) { Revise(next); return; }
                var source = offer.SourceLab ?? offer.Lab;
                nav.Push(() => new("Use this lab across providers?",
                    [
                        new("all", $"Use {lab} for all {source} models", () => Map(source, lab, () => Revise(next), skipId: plan.Id)),
                        new("one", "Only this model", () => Revise(next)),
                        new("cancel", "Cancel", nav.Back)
                    ], [$"{source}  →  {lab}", "The model and title edits apply only to this release."]));
            }
            void Edit() => nav.Ask("Canonical ID including variants", offer.Name.Id, id =>
                nav.Ask("Title with variants (provider added automatically)", offer.Name.Title, title =>
                    Edited(id, title)), false, "Use lowercase lab/model. Preserve dates and variant suffixes.");
            void Choose(Canonical model)
            {
                var chosen = Resolver.UseCanonical(offer, model);
                Revise(chosen with { Id = state.MapLab(chosen.Id) });
            }
            void Select() => nav.Push(() => new("Choose a canonical model", (names.Data?.Models ?? [])
                .OrderBy(m => m.Title).Select(m => new Choice(m.Id, $"{m.Title}   {m.Id}", () =>
                    Choose(m)))), results: true);
            nav.Push(() =>
            {
                List<Choice> choices = [new("continue", plan.Kind == ActionKind.Add ? "Review and add" : "Review and apply", () => Approve([plan], parent))];
                if (!offer.Dynamic)
                {
                    if (offer.Suggested != null) choices.Add(new("new", "Preview latest suggested name", () => Revise(offer.Suggested)));
                    choices.Add(new("choose", "Choose from models.dev", Select));
                    choices.Add(new("edit", "Edit lab, model and title", Edit));
                }
                return new(plan.Kind + " preview", choices,
                    [$"Alias   {plan.Alias}", $"Display   {plan.Changes.Desired[Metadata.DisplayNameField].GetString()}",
                     $"Route   {plan.Row.Model}", offer.Evidence,
                     .. offer.Suggested == null ? Array.Empty<string>() : new[] { $"Suggested   {offer.Suggested.Id} · {offer.Suggested.Title}" }]);
            });
        });
    }

    private void Approve(Plan[] plans, Page parent, Action? resume = null)
    {
        var manager = Management();
        string label = plans.Length == 1 ? plans[0].Kind.ToString() : $"Rename {plans.Length} deployments";
        nav.Confirm(label + "?", plans.SelectMany(PlanLines).ToArray(), label, () =>
            Run("Rechecking and applying changes", ct => manager.Commit(plans, ct),
                results =>
                {
                    nav.PopTo(parent);
                    if (plans[0].Kind == ActionKind.Remove && results.All(r => r.Success)) { nav.Back(); nav.Back(); }
                    Finished(results);
                    if (resume != null && results.All(r => r.Success)) resume();
                }, FailedWrite));
    }

    private void SelectDeployments(bool rename)
    {
        HashSet<string> selected = [];
        var parent = nav.Page;
        string action = rename ? "Review names" : "Sync";

        void Review()
        {
            if (selected.Count == 0) { nav.Notice = "Select one or more deployments"; return; }
            if (!rename) { PreviewSync(selected); return; }
            var manager = Management();
            var intents = selected.Select(id => new Intent(ActionKind.Rename, id)).ToArray();
            Run("Checking selected routes", ct => manager.Preview(intents, ct), previews =>
            {
                var plans = previews.Select(r => r.Plan).OfType<Plan>().ToArray();
                var details = previews.SelectMany(p => p.Plan != null ? PlanLines(p.Plan)
                    : new[] { $"Skipped   {p.Intent.Target} · {p.Problem}" }).ToArray();
                nav.Push(() => new("Review name changes",
                    plans.Length == 0 ? [new("back", "Edit selection", nav.Back)] :
                    [new("back", "Edit selection", nav.Back),
                     new("confirm", $"Review {plans.Length} eligible rows for approval", () => Approve(plans, parent))],
                    details));
            });
        }
        PickRows(action, deployments.Where(b => b.Included).Select(b =>
            (b.Row.Id, $"{b.Row.Alias} · {b.Row.Model}")), selected, Review);
    }

    private void PickRows(string action, IEnumerable<(string Id, string Label)> rows, HashSet<string> selected, Action review)
    {
        void Toggle(string id) { if (!selected.Remove(id)) selected.Add(id); }
        nav.Push(() => new($"{action}   {selected.Count} selected",
            rows.Select(row => new Choice(row.Id, $"{(selected.Contains(row.Id) ? "[x]" : "[ ]")} {row.Label}",
                () => Toggle(row.Id), row.Id)), Hint: "Space toggle   Ctrl+A all/none   Enter review   / filter   Esc back",
            Apply: review, Selected: selected));
    }

    private void PreviewSync(IReadOnlySet<string>? selection, string? provider = null)
    {
        var manager = Management();
        if (selection?.Count == 0) { nav.Message("Sync", "No deployments included in this sync."); return; }
        Run("Reading live catalogs for preview", ct => manager.Sync(true, selection, ct, providerId: provider), preview =>
        {
            if (preview.Length == 0) { nav.Message("Sync", "No models included in sync."); return; }
            var scopeIds = preview.Where(p => p.Success).Select(p => p.Target).ToHashSet();
            var lines = SyncLines(preview);
            if (preview.All(p => !p.Success)) { nav.Message("Sync unavailable", lines); return; }
            string scope = provider == null ? "" : " on " + files.Providers[provider].Definition.DisplayName;
            nav.Confirm($"Sync {scopeIds.Count} {(scopeIds.Count == 1 ? "model" : "models")}{scope}?", lines, "Run sync",
                () => Run("Synchronizing models", ct => manager.Sync(false, scopeIds, ct, preview, provider), results =>
                {
                    Reload();
                    var all = results.Concat(preview.Where(p => !p.Success)).ToArray();
                    nav.Message(all.All(r => r.Success) ? "Sync complete" : "Sync incomplete", SyncLines(all));
                }, FailedWrite));
        });
    }

    private void PendingActions() => nav.Push(() => new("Interrupted operations",
        Suspended().Select(pair => new Choice("review/" + pair.Key,
            $"Suspended   {pair.Value.Provider}   {pair.Key}", () =>
            {
                var history = pair.Value;
                var binding = deployments.SingleOrDefault(b => b.Row.Id == pair.Key);
                var current = binding?.Row;
                var manager = Management();
                nav.Confirm("Clear suspended sync history?",
                    [history.Review ?? binding!.Reason, $"Deployment   {pair.Key}", $"Previously   {history.Provider} · {history.Route}",
                     current == null ? "Not visible in current inventory." : $"Now   {current.Alias} · {current.Model}",
                     "Keep LiteLLM unchanged. A visible route stays excluded until you include it."],
                    "Clear history", () => Run("Verifying current state",
                        ct => manager.ResetHistory(pair.Key, history, current, ct),
                        message => { Reload(); nav.Notice = message; }, FailedWrite));
            })).Concat(state.Pending.Select(pair => new Choice(pair.Key, $"{pair.Value.Action}   {pair.Value.Provider}   {pair.Value.Target}", () =>
        {
            var p = pair.Value;
            void Recover(bool clear)
            {
                var manager = Management();
                Run("Checking current gateway state", ct => manager.Recover(pair.Key, p, clear, ct), message =>
                {
                    nav.Back();
                    Reload();
                    nav.Message("Review", message);
                }, FailedWrite);
            }
            nav.Push(() => new("Review pending " + p.Action,
                [
                    new("check", "Verify result and complete if it matches", () => nav.Confirm("Verify approved result?",
                        ["No repeated writes. Exact matching deployments can resume sync."], "Verify", () => Recover(false))),
                    new("clear", "Clear locally after manual review", () => nav.Confirm("Clear this pending action?",
                        ["Verify the outcome in LiteLLM first. Any surviving deployment will be excluded from sync."], "Clear locally", () => Recover(true)))
                ], [p.Target, p.Alias ?? p.Provider, $"Started {p.Started:u}"]));
        }))), PendingCount == 0 ? ["No pending actions."] : null));
}
