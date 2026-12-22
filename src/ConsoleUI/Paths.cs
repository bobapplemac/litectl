namespace Litectl.ConsoleUI;

internal sealed partial class Tui
{
    private void PreviewPaths(bool includeLab)
    {
        var parent = nav.Page;
        var original = settings;
        bool changing = includeLab != original.IncludeLab;
        string format = includeLab ? "provider/lab/model" : "provider/model";
        void SaveOnly() => nav.Confirm("Save setting only?",
            [$"New paths   {format}", "Existing aliases stay unchanged."], "Save setting", () =>
            {
                original.CheckCurrent();
                nav.PopTo(parent);
                Change("naming.include_lab", includeLab);
            });

        if ((offline || !settings.Configured) && changing) { SaveOnly(); return; }
        var manager = Management();
        static string Diff(Plan plan) => $"{plan.Row.Alias} → {plan.Alias}";
        void Review(Plan[] plans)
        {
            if (plans.Length == 0) { nav.Notice = "Select one or more deployments"; return; }
            nav.Confirm(plans.Length == 1 ? "Change 1 model path?" : $"Change {plans.Length} model paths?",
                ["Only LiteLLM aliases change. Update client references to the old paths.",
                 .. changing ? new[] { $"Save {format} after all selected paths verify." } : Array.Empty<string>(),
                 .. plans.Select(Diff)], changing ? "Apply paths and save setting" : "Apply paths", () =>
                Run("Updating and verifying aliases", ct => manager.CommitPaths(includeLab, plans, ct), results =>
                {
                    nav.PopTo(parent);
                    if (changing && results.All(r => r.Success)) settings = original.With("naming.include_lab", includeLab);
                    Finished(results);
                    if (changing && results.Any(r => !r.Success)) nav.Notice = "Setting unchanged · verified aliases remain changed";
                }, error => { nav.PopTo(parent); FailedWrite(error); }));
        }

        Run("Checking visible model paths", ct => manager.PreviewPaths(includeLab, ct), preview =>
        {
            var plans = preview.Eligible;
            void Pick()
            {
                HashSet<string> selected = [];
                PickRows("Model paths", plans.Select(p => (p.Id, Diff(p))), selected,
                    () => Review(plans.Where(p => selected.Contains(p.Id)).ToArray()));
            }
            List<Choice> choices = [];
            if (plans.Length > 0)
            {
                choices.Add(new("all", "Apply to all eligible deployments", () => Review(plans)));
                choices.Add(new("pick", "Select individual deployments", Pick));
            }
            if (changing) choices.Add(new("save", "Save setting only", SaveOnly));
            choices.Add(new("cancel", "Cancel", nav.Back));
            nav.Push(() => new("Preview model paths", choices,
                [$"{format}   {plans.Length} eligible · {preview.Conflicts.Length} conflicts · {preview.Skipped.Length} skipped · {preview.Unchanged} unchanged",
                 "Only aliases change. Old paths may stop working in clients.",
                 .. preview.Conflicts.Select(s => "Conflict   " + s),
                 .. plans.Select(Diff),
                 .. preview.Skipped.Select(s => "Skipped   " + s)]));
        });
    }
}
