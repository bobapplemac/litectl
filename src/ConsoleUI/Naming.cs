namespace Litectl.ConsoleUI;

internal sealed partial class Tui
{
    private Offering? CurrentOffer(Binding binding)
    {
        if (binding.Provider is not { } provider || catalogs.GetValueOrDefault(provider.Id)?.Data is not { } catalog)
            return null;
        string key = Registry.Key(provider.Id, binding.History?.Route ?? binding.Lookup(catalog));
        return offers.FirstOrDefault(o => o.Key == key);
    }

    private IEnumerable<Binding> RegisteredRows(string key) => deployments.Where(b =>
        b.History is { } h ? Registry.Key(h.Provider, h.Route) == key : CurrentOffer(b)?.Key == key);

    private IEnumerable<Choice> Reviews()
    {
        foreach (var binding in deployments.Where(b => b.Included))
        {
            var o = CurrentOffer(binding);
            if (o == null || o.Dynamic) continue;
            string? issue = o.Suggested != null ? "Name changed" : o.ConfirmIdentity ? "Check name"
                : deployments.Any(b => b.Row.Id != binding.Row.Id &&
                    b.Row.Alias.Equals(o.Alias, StringComparison.OrdinalIgnoreCase)) ? "Alias in use"
                : binding.History?.Name is { } h && !state.Equivalent(h, o.Name)
                    ? "Name changed" : null;
            if (issue != null) yield return new(binding.Row.Id, $"{issue}   {binding.Row.Alias}",
                () => Preview(new(ActionKind.Rename, binding.Row.Id)));
        }
    }

    private void Naming() => nav.Push(() => new("Naming",
        [
            new("suffix", "Provider suffix   " + (settings.ProviderSuffix == "always" ? "Every model" : "Duplicate titles only"),
                () => nav.Push(() => new("Provider suffix",
                [
                    new("always", "Every model (default)", () => Change("sync.provider_suffix", "always")),
                    new("duplicates", "Duplicate titles only", () => Change("sync.provider_suffix", "duplicates"))
                ], ["Example   Ergo 1.0 · OpenRouter", "Applies to shared LiteLLM display names on the next sync.",
                    "Current   " + (settings.ProviderSuffix == "always" ? "Every model" : "Duplicate titles only")]))),
            new("path", $"Include lab in model path   {OnOff(settings.IncludeLab)}", PathSettings),
            new("labs", $"Lab mappings   {state.LabMappings.Count}", Labs),
            new("models", $"Model overrides   {state.Decisions.Count(p => p.Value.IsOverride())}", Overrides),
            new("review", $"Needs review   {Reviews().Count()}", () => nav.Push(() =>
                new("Needs review", Reviews().Append(new("bulk", "Review names in bulk", () => SelectDeployments(true))),
                    [!online ? "Connect to check deployed models." : Reviews().Any() ? "Select a name to review it."
                        : "No issues found in available catalogs for included deployments."])))
        ], ["Use models.dev names unless a rule below applies."]));

    private void PathSettings() => nav.Push(() => new("Include lab in model path",
        [
            new("toggle", settings.IncludeLab ? "Omit lab from model paths" : "Include lab in model paths",
                () => PreviewPaths(!settings.IncludeLab)),
            .. online ? new[] { new Choice("review", "Review existing model paths", () => PreviewPaths(settings.IncludeLab)) } : []
        ],
        [
            "On    openrouter/amazon/ergo-1.0" + (settings.IncludeLab ? "   current" : ""),
            "Off   openrouter/ergo-1.0" + (!settings.IncludeLab ? "   current" : ""),
            online ? "Preview existing aliases before saving." : "Offline saves affect new paths only.",
            "Sync preserves paths. Renames can break client references."
        ]));

    private void Labs() => nav.Push(() => new("Lab mappings",
        [
            .. state.LabMappings.OrderBy(p => p.Key).Select(pair => new Choice(pair.Key, $"{pair.Key}  →  {pair.Value}",
                () => nav.Push(() => new(pair.Key,
                [
                    new("edit", "Change preferred lab", () => Preferred(pair.Key, pair.Value, true)),
                    new("remove", "Remove mapping", () => Map(pair.Key, null, editing: true))
                ], [$"Preferred lab   {pair.Value}"])))),
            new("add", "Add mapping", () => nav.Ask("Original lab", "", text =>
            {
                var lab = text.Trim().ToLowerInvariant();
                if (!ModelName.Valid(lab + "/x", "x")) throw new ConfigurationError("Enter a lab such as zhipuai.");
                Preferred(lab, state.LabMappings.GetValueOrDefault(lab) ?? "");
            }, false, "Enter the source lab, for example zhipuai."))
        ], ["Applies across providers and variants. Upstream routes stay unchanged."]));

    private void Preferred(string source, string current, bool editing = false) =>
        nav.Ask("Preferred lab", current, text => Map(source, text.Trim().ToLowerInvariant(), editing: editing), false,
            $"Replace {source} across all providers. Example   z-ai");

    private void SaveNaming(Action<State> edit, Action done)
    {
        if (stateError != null) throw new ConfigurationError(stateError);
        var expected = state;
        Run("Saving naming preferences", async ct =>
        {
            using var file = await Disk.Acquire(settings.Data, ct);
            settings.CheckCurrent();
            var fresh = State.Load(settings);
            if (!fresh.LabMappings.OrderBy(x => x.Key).SequenceEqual(expected.LabMappings.OrderBy(x => x.Key)) ||
                !fresh.Decisions.OrderBy(x => x.Key).SequenceEqual(expected.Decisions.OrderBy(x => x.Key)))
                throw new ConfigurationError("Naming preferences changed. Refresh inventory and try again.");
            edit(fresh);
            fresh.Save(settings);
            return fresh;
        }, updated =>
        {
            state = updated;
            Rebuild();
            done();
        });
    }

    private void Map(string source, string? target, Action? resume = null, bool editing = false, string? skipId = null)
    {
        var rules = new Dictionary<string, string>(state.LabMappings);
        if (target == null) rules.Remove(source);
        else rules[source] = target;
        if (!State.ValidLabs(rules)) throw new ConfigurationError("Use two different lab names. Mappings cannot form chains or cycles.");
        var parent = nav.Page;
        var label = source + "  →  " + (target ?? "original lab");
        var requests = deployments.Where(b => settings.IncludeLab && b.Included && b.Row.Id != skipId && CurrentOffer(b) is { Dynamic: false } o &&
                o.SourceLab == source && b.Row.Alias != Registry.Key(o.Provider.Id, (target ?? source) + o.Name.Id[o.Lab.Length..]))
            .Select(b => new Intent(ActionKind.Rename, b.Row.Id)).ToArray();

        void Show(Preview[] items)
        {
            var plans = items.Select(i => i.Plan).OfType<Plan>().Where(p => p.Offer is { ConfirmIdentity: false } offer &&
                offer.SourceLab == source && p.Row.Alias != p.Alias).ToArray();
            string[] lines = [label, "Future names across providers. Sync keeps existing aliases.",
                $"Eligible renames in the current inventory   {plans.Length}",
                .. plans.Select(p => $"{p.Row.Alias}  →  {p.Alias}"),
                .. items.Where(i => i.Plan == null).Select(i => "Skipped   " +
                    deployments.FirstOrDefault(b => b.Row.Id == i.Intent.Target)?.Row.Alias + " · " + i.Problem),
                .. items.Where(i => i.Plan?.Offer?.ConfirmIdentity == true).Select(i => "Check name first   " + i.Plan!.Row.Alias)];
            void Save(bool rename) => SaveNaming(data =>
            {
                if (target == null) data.LabMappings.Remove(source);
                else data.LabMappings[source] = target;
            }, () =>
            {
                nav.PopTo(parent);
                if (editing) nav.Back();
                nav.Notice = "Lab mapping saved";
                if (rename) Approve(plans, nav.Page, resume);
                else resume?.Invoke();
            });
            nav.Confirm("Save lab mapping?", lines, "Save only · keep existing aliases", () => Save(false),
                plans.Length == 0 ? null : new("rename", $"Save and review {plans.Length} renames", () => Save(true)));
        }
        if (requests.Length == 0) Show([]);
        else
        {
            var manager = Management();
            Run("Checking affected deployments", ct => manager.Preview(requests, ct, rules), Show);
        }
    }

    private void Overrides() => nav.Push(() => new("Model overrides",
        state.Decisions.Where(p => p.Value.IsOverride()).OrderBy(p => p.Key).Select(pair =>
        {
            var decision = pair.Value;
            return new Choice(pair.Key, $"{decision.Name.Title}   {pair.Key}", () => nav.Push(() =>
                new(decision.Name.Title,
                    [
                        .. RegisteredRows(pair.Key).Where(b => b.Included).Select(b => new Choice(b.Row.Id,
                            "Edit   " + b.Row.Alias, () => Preview(new(ActionKind.Rename, b.Row.Id)))),
                        new("reset", "Forget override", () => nav.Confirm("Forget this override?",
                            ["Existing deployments keep their names until reviewed."], "Forget", () =>
                                SaveNaming(data =>
                                {
                                    if (data.Decisions.GetValueOrDefault(pair.Key) != decision)
                                        throw new ConfigurationError("This name changed. Reopen Naming.");
                                    data.Decisions.Remove(pair.Key);
                                }, nav.Back)))
                    ], [$"Original   {decision.Candidate.Id} · {decision.Candidate.Title}",
                        $"Override   {(decision.KeepLab ? decision.Name.Id : state.MapLab(decision.Name.Id))} · {decision.Name.Title}"])));
        }).Append(new("add", "Edit a deployed model", () => nav.Push(() => new("Choose a model",
            deployments.Where(b => b.Included).Select(b => new Choice(b.Row.Id, b.Row.Alias,
                () => Preview(new(ActionKind.Rename, b.Row.Id))))), results: true))),
        ["Edit a name for a single release or variant."]));
}
