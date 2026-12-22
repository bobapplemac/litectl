using System.Text.Json;

namespace Litectl.ConsoleUI;

internal sealed partial class Tui
{
    private Manager Management()
    {
        if (stateError != null) throw new ConfigurationError(stateError);
        if (offline) throw new ConfigurationError("Go online in Settings before managing models.");
        if (!settings.Configured) throw new ConfigurationError("Connect to LiteLLM in Settings before continuing.");
        return new(settings, api);
    }

    internal static IEnumerable<string> Differences(IEnumerable<FieldChange> fields)
    {
        foreach (var field in fields)
        {
            if (field.Field == SupportedParameters.Field)
            {
                string[] old = field.Before as string[] ?? [];
                var current = Metadata.Strings(field.After);
                var added = current.Except(old).ToArray();
                var removed = old.Except(current).ToArray();
                if (old.Length == 0 && current.Length == 0) yield return "OpenAI parameters  Set explicit empty list";
                if (added.Length > 0) yield return "Add parameters     " + string.Join(", ", added);
                if (removed.Length > 0) yield return "Remove parameters  " + string.Join(", ", removed);
                continue;
            }
            string Format(JsonElement value)
            {
                if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var n))
                {
                    if (Metadata.BasePricing.Contains(field.Field) && n >= 0 && n <= decimal.MaxValue / 1_000_000)
                        return n == 0 ? "Free" : "$" + (n * 1_000_000).ToString("0.######################", System.Globalization.CultureInfo.InvariantCulture) + "/M";
                    if (field.Field.StartsWith("max_")) return n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
                }
                return Display(value);
            }
            string before = field.Before == null ? "unset" : Format(JsonSerializer.SerializeToElement(field.Before));
            string label = field.Field switch
            {
                "input_cost_per_token" => "Input price", "output_cost_per_token" => "Output price",
                "cache_read_input_token_cost" => "Cache read", "cache_creation_input_token_cost" => "Cache write",
                "max_input_tokens" => "Context", "max_output_tokens" => "Max output", _ => Field(field.Field)
            };
            yield return $"{label,-18} {before} → {Format(field.After)}";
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
            yield return "Permanently delete only this model from LiteLLM.";
            if (Deployment.Text(plan.Row.Info, "team_id") is { } team)
                yield return $"Team   {team} · removing the last route can affect team and project access.";
            if (Deployment.Text(plan.Row.Info, "team_public_model_name") is { } teamAlias)
                yield return $"Team alias   {teamAlias}";
            if (Deployment.Boolean(plan.Row.Info, "member_auto_router") == true)
                yield return "Removing this router can affect its dependent clients.";
        }
        if (plan.Kind == ActionKind.Enable) yield return "Reset missing history. Require renewed exact presence.";
        if (plan.Kind == ActionKind.Disable) yield return "Stop serving this model. It will stay blocked until manually enabled.";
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

    private static string Category(string note) =>
        note.StartsWith("Free until ") || note.StartsWith("Provider expiry") || note.StartsWith("Retires ") || note.StartsWith("Replacement ") ? "expirations"
        : note == EndpointPrices.Estimate || note.StartsWith("Pricing ") || note.StartsWith("Preserved existing schedule")
            || note.StartsWith("No exact published") ? "pricing" : "notices";

    private static bool Removal(Outcome row) => row.Success && row.Result.StartsWith("remove permanently");

    private static bool Changed(Outcome row) => row.Changes?.Length > 0 || row.Result.StartsWith("disable")
        || row.Result.StartsWith("enable") || Removal(row);

    internal static string[] SyncLines(Outcome[] rows, bool preview = false)
    {
        int failed = rows.Count(r => !r.Success), changed = rows.Count(r => r.Success && Changed(r));
        var lines = new List<string> {
            $"{rows.Length} checked · {changed} {(preview ? "to change" : "changed")} · {rows.Length - changed - failed} unchanged · {failed} failed"
        };
        int removals = rows.Count(Removal);
        if (removals > 0) lines.Add($"Permanent removals   {removals} · {(preview ? "Cannot be undone" : "Verified")}");
        if (rows.Any(r => r.Changes?.Any(f => f.Billing) == true && r.Notes?.Contains(EndpointPrices.Estimate) == true))
            lines.Add("Estimated prices use the highest published rates per million tokens.");
        foreach (var row in rows.OrderByDescending(Removal).ThenBy(r => r.Success))
        {
            var warnings = (row.Notes ?? []).Where(n => Category(n) == "notices").ToArray();
            if (row.Success && !Changed(row) && row.Result == "unchanged · Present" && warnings.Length == 0) continue;
            lines.Add("");
            lines.Add(row.ModelTitle ?? row.Alias ?? row.Target);
            if (!row.Success || row.Result is not ("update · Present" or "unchanged · Present")) lines.Add("  " + row.Result);
            if (Removal(row))
            {
                lines.Add("  Alias   " + row.Alias);
                lines.Add("  Deployment ID   " + row.Target);
            }
            lines.AddRange(Differences(row.Changes ?? []).Select(l => "  " + l));
            lines.AddRange(warnings);
        }
        return [.. lines];
    }

    private Choice[] SyncReviews(Outcome[] rows)
    {
        List<Choice> choices = [];
        foreach (string category in new[] { "pricing", "expirations", "notices" })
        {
            var items = rows.Where(r => r.Notes?.Any(n => Category(n) == category) == true).ToArray();
            if (items.Length == 0) continue;
            string title = "Review " + category;
            choices.Add(new(category, $"{title}   {items.Length}", () => nav.Push(() => new(title,
                items.Select(row =>
                {
                    var reasons = row.Notes!.Where(n => Category(n) == category).ToArray();
                    string path = row.Alias ?? row.Target;
                    var binding = deployments.FirstOrDefault(b => b.Row.Id == row.Target);
                    string name = binding == null ? path : Deployment.Text(binding.Row.Info, Metadata.DisplayNameField) ?? path;
                    if (binding?.Provider is { } provider) name = DisplayTitles.BaseTitle(name, provider);
                    string reason = reasons[0] == EndpointPrices.Estimate ? row.RateSummary ?? "Highest rates" : reasons[0];
                    string[] rates = row.RateSummary != null && category == "pricing" ? [row.RateSummary + " per million tokens"] : [];
                    return new Choice(row.Target, $"{Frame.Cell(name, 32)}  {Frame.Cell(row.Provider, 14)}  {reason}",
                        () => nav.Message(name, [path, .. reasons, .. rates, .. Differences(row.Changes ?? [])]), path);
                }), Header: $"{Frame.Cell("Model", 32)}  {Frame.Cell("Provider", 14)}  Reason / USD per million"), results: true)));
        }
        return [.. choices];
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
        nav.Message("Action incomplete", Problems.Describe(error), "Review pending actions in Models before retrying.");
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
                    [new("open", "Review existing model", () => Inspect(existing))],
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
        string label = plans.Length == 1 ? plans[0].Kind.ToString() : $"Rename {plans.Length} models";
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

    private void SelectNames()
    {
        HashSet<string> selected = [];
        var parent = nav.Page;

        void Review()
        {
            if (selected.Count == 0) { nav.Notice = "Select one or more models"; return; }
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
        PickRows("Review names", deployments.Where(b => b.Included).Select(b =>
            (b.Row.Id, $"{b.Row.Alias} · {b.Row.Model}")), selected, Review);
    }

    private void PickRows(string action, IEnumerable<(string Id, string Label)> rows, HashSet<string> selected, Action review)
    {
        void Toggle(string id) { if (!selected.Remove(id)) selected.Add(id); }
        nav.Push(() => new($"{action}   {selected.Count} selected",
            rows.Select(row => new Choice(row.Id, $"{(selected.Contains(row.Id) ? "[x]" : "[ ]")} {row.Label}",
                () => Toggle(row.Id), row.Id)), Hint: "[Space] Toggle  [Ctrl+A] All  [Enter] Review  [/] Filter  [Esc] Back",
            Apply: review, Selected: selected));
    }

    private void PreviewSync(IReadOnlySet<string>? selection, string? provider = null)
    {
        var manager = Management();
        if (selection?.Count == 0) { nav.Message("Sync", "No models included in this sync."); return; }
        Run("Reading live catalogs for preview", ct => manager.Sync(true, selection, ct, providerId: provider), preview =>
        {
            if (preview.Length == 0) { nav.Message("Sync", "No models included in sync."); return; }
            var scopeIds = preview.Where(p => p.Success).Select(p => p.Target).ToHashSet();
            var lines = SyncLines(preview, preview: true);
            if (preview.All(p => !p.Success)) { nav.Message("Sync unavailable", lines); return; }
            string scope = provider == null ? "" : " on " + files.Providers[provider].Definition.DisplayName;
            nav.Confirm($"Sync {scopeIds.Count} {(scopeIds.Count == 1 ? "model" : "models")}{scope}?", lines, preview.Any(Removal) ? $"Run sync and permanently remove {preview.Count(Removal)}" : "Run sync",
                () => Run("Synchronizing models", ct => manager.Sync(false, scopeIds, ct, preview, provider), results =>
                {
                    Reload();
                    var all = results.Concat(preview.Where(p => !p.Success)).ToArray();
                    var reviews = SyncReviews(all);
                    nav.Push(() => new(all.All(r => r.Success) ? "Sync complete" : "Sync incomplete",
                        [new("back", "Back", nav.Back), .. reviews], SyncLines(all)));
                }, FailedWrite), reviews: SyncReviews(preview));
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
                        ["No repeated writes. Exact matching models can resume sync."], "Verify", () => Recover(false))),
                    new("clear", "Clear locally after manual review", () => nav.Confirm("Clear this pending action?",
                        ["Verify the outcome in LiteLLM first. Any surviving model will be excluded from sync."], "Clear locally", () => Recover(true)))
                ], [p.Target, p.Alias ?? p.Provider, $"Started {p.Started:u}"]));
        }))), PendingCount == 0 ? ["No pending actions."] : null));
}
