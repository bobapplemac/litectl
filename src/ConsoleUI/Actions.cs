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
            string before = field.Before == null ? "unset" : JsonSerializer.Serialize(field.Before);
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
        if (plan.Kind is ActionKind.Adopt or ActionKind.Rename)
            yield return "Renaming may break client references. Future sync restores known values over manual edits.";
        if (plan.Kind == ActionKind.Release) yield return "Keep this deployment exactly as it is. Stop synchronization and clear missing history.";
        if (plan.Kind == ActionKind.Remove) yield return "Permanently delete only this deployment from LiteLLM.";
        if (plan.Kind == ActionKind.Enable) yield return "Reset missing history. Require renewed exact presence.";
        if (plan.Kind == ActionKind.Disable) yield return "Stop serving this deployment. It will stay blocked until manually enabled.";
        foreach (var sibling in plan.Siblings) yield return $"Sibling retained   {sibling.Id} · {sibling.Model}";
        if (plan.Offer is { } offer)
        {
            yield return $"Display   {offer.Name.Title}";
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

    private void Finished(Outcome[] results)
    {
        Reload();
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
                    [new("open", "Review existing deployment", () => Inspect(existing)), new("back", "Back", nav.Back)],
                    [preview.Problem!, existing]));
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
            void Edit() => nav.Ask("Canonical ID including variants", offer.Name.Id, id =>
                nav.Ask("Display name including variant labels", offer.Name.Title, title =>
                    Revise(new(id.Trim().ToLowerInvariant(), title.Trim(), true))), false, "Use lowercase lab/model. Preserve dates and variant suffixes.");
            void Select() => nav.Push(() => new("Choose a canonical model", (names.Data?.Models ?? [])
                .OrderBy(m => m.Title).Select(m => new Choice(m.Id, $"{m.Title}   {m.Id}", () =>
                    Revise(Resolver.UseCanonical(offer, m))))), results: true);
            nav.Push(() =>
            {
                List<Choice> choices = [new("continue", "Review and confirm this exact offering", () => Approve([plan], parent))];
                if (!offer.Dynamic)
                {
                    if (offer.Suggested != null) choices.Add(new("new", "Preview latest suggested name", () => Revise(offer.Suggested)));
                    choices.Add(new("choose", "Choose from models.dev", Select));
                    choices.Add(new("edit", "Edit lab, model and title", Edit));
                }
                choices.Add(new("cancel", "Skip", nav.Back));
                return new(plan.Kind + " preview", choices, PlanLines(plan));
            });
        });
    }

    private void Approve(Plan[] plans, Page parent)
    {
        var manager = Management();
        string label = plans.Length == 1 ? plans[0].Kind.ToString() : $"Adopt {plans.Length} deployments";
        nav.Confirm(label + "?", plans.SelectMany(PlanLines).ToArray(), label, () =>
            Run("Rechecking and applying changes", ct => manager.Commit(plans, ct),
                results => { nav.PopTo(parent); Finished(results); }, FailedWrite));
    }

    private void SelectDeployments(bool adoption)
    {
        HashSet<string> selected = [];
        var parent = nav.Page;
        var ownership = adoption ? Ownership.Unmanaged : Ownership.Managed;
        string action = adoption ? "Adopt" : "Sync";
        void Toggle(string id) { if (!selected.Remove(id)) selected.Add(id); }
        void Review()
        {
            if (selected.Count == 0) { nav.Notice = "Select one or more deployments"; return; }
            if (!adoption) { PreviewSync(selected); return; }
            var manager = Management();
            var intents = selected.Select(id => new Intent(ActionKind.Adopt, id)).ToArray();
            Run("Checking selected routes", ct => manager.Preview(intents, ct), previews =>
            {
                var plans = previews.Select(r => r.Plan).OfType<Plan>().ToArray();
                var details = previews.SelectMany(p => p.Plan != null ? PlanLines(p.Plan)
                    : new[] { $"Skipped   {p.Intent.Target} · {p.Problem}" }).ToArray();
                nav.Push(() => new("Adoption review",
                    plans.Length == 0 ? [new("back", "Edit selection", nav.Back)] :
                    [new("back", "Edit selection", nav.Back),
                     new("confirm", $"Review {plans.Length} eligible rows for approval", () => Approve(plans, parent))],
                    details));
            });
        }
        nav.Push(() => new($"{action}   {selected.Count} selected",
            deployments.Where(b => b.Ownership == ownership).Select(b =>
            {
                string id = b.Row.Id;
                return new Choice(id, $"{(selected.Contains(id) ? "[x]" : "[ ]")} {b.Row.Alias} · {b.Row.Model}",
                    () => Toggle(id), id, () => Toggle(id));
            }), null, "Space / Enter toggle   F2 review   / search   Esc back", Review));
    }

    private void PreviewSync(IReadOnlySet<string>? selection)
    {
        var manager = Management();
        var scope = selection ?? state.Deployments.Keys.ToHashSet();
        if (scope.Count == 0) { nav.Message("Sync", "No managed deployments selected."); return; }
        Run("Reading live catalogs for preview", ct => manager.Sync(true, scope, ct), preview =>
        {
            var lines = preview.SelectMany(OutcomeLines).ToArray();
            if (preview.All(p => !p.Success)) { nav.Message("Sync unavailable", lines); return; }
            nav.Confirm("Commit sync? Only unchanged plans will run.", lines, "Run sync",
                () => Run("Synchronizing selected deployments", ct => manager.Sync(false, scope, ct, preview), Finished, FailedWrite));
        });
    }

    private void PendingActions() => nav.Push(() => new("Interrupted operations",
        state.Deployments.Where(p => p.Value.Review != null).Select(pair => new Choice("review/" + pair.Key,
            $"Suspended   {pair.Value.Provider}   {pair.Key}", () =>
            {
                var owner = pair.Value;
                var current = deployments.SingleOrDefault(b => b.Row.Id == pair.Key)?.Row;
                var manager = Management();
                nav.Confirm("Release suspended ownership?",
                    [owner.Review!, $"Deployment   {pair.Key}", $"Previously   {owner.Provider} · {owner.Route}",
                     current == null ? "Not visible in current inventory." : $"Now   {current.Alias} · {current.Model}",
                     "Keep the gateway untouched. You must adopt again to resume."],
                    "Clear local management", () => Run("Verifying current state",
                        ct => manager.Relinquish(pair.Key, owner, current, ct),
                        message => { Reload(); nav.Message("Released", message); }, FailedWrite));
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
                        ["No repeated writes. Exact matching deployments can resume management."], "Verify", () => Recover(false))),
                    new("clear", "Clear locally after manual review", () => nav.Confirm("Relinquish management?",
                        ["Verify the outcome in LiteLLM first. A surviving deployment will need fresh adoption."], "Clear and release", () => Recover(true)))
                ], [p.Target, p.Alias ?? p.Provider, $"Started {p.Started:u}"]));
        }))), PendingCount == 0 ? ["No pending actions."] : null));
}
