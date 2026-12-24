namespace Litectl.ConsoleUI;

internal sealed partial class Tui
{
    private void ConnectProvider(ProviderDefinition provider, Page? returnTo = null)
    {
        if (credentials.Status(provider.Credential) is Access.Denied or Access.Ambiguous or Access.Failed or Access.Verified)
        {
            nav.Notice = "Default credential unavailable for creation · select a verified name or check permissions.";
            LinkExisting(provider, returnTo);
            return;
        }
        ReviewConnection(provider, provider.Credential, ConnectionAction.Create, returnTo ?? nav.Page, returnTo != null);
    }

    private void LinkExisting(ProviderDefinition provider, Page? returnTo = null)
    {
        var parent = returnTo ?? nav.Page;
        string name = state.For(provider).Primary;
        void Choose(string selected) => ReviewConnection(provider, selected, ConnectionAction.Associate, parent, returnTo != null);
        nav.Push(() => new("Existing credential",
            credentials.Names.Values.Where(c => c.Status == Access.Verified).OrderBy(c => c.Name)
                .Select(c => new Choice(c.Name, c.Name + "   " + c.Adapter, () => Choose(c.Name)))
                .Append(new("lookup", "Enter exact name", () => nav.Ask("Existing LiteLLM credential", name, Choose))),
            ["Search known credentials or press F2 to look up the exact name."],
            "Type to filter  [Enter] Select  [F2] Exact lookup  [Esc] Back", () =>
            {
                var query = nav.Page.Query.Trim();
                nav.Ask("Existing LiteLLM credential", query == "" ? name : query, Choose);
            }), results: true);
    }

    private void ReviewConnection(ProviderDefinition provider, string name, ConnectionAction action, Page parent, bool openProvider = false)
    {
        var manager = Management();
        Run("Checking connection · " + provider.DisplayName, ct => manager.Connection(provider.Id, name, action, ct), plan =>
        {
            void Apply(string? secret) => Run("Updating provider · " + provider.DisplayName, ct => manager.Connect(plan, secret, ct),
                outcomes =>
                {
                    nav.PopTo(parent);
                    if (outcomes.Any(o => !o.Success)) { Finished(outcomes); return; }
                    if (openProvider) Provider(provider.Id);
                    Reload();
                    nav.Notice = outcomes.Last().Result;
                }, FailedWrite);
            if (action is ConnectionAction.Pause or ConnectionAction.Resume)
            {
                bool pause = action == ConnectionAction.Pause;
                string verb = pause ? "Pause" : "Resume";
                nav.Confirm($"{verb} {provider.DisplayName}?",
                    [settings.Gateway, pause ? "Stop serving the listed enabled models for all clients, including sync exclusions."
                           : "Restore only models disabled by this pause. Other blocks are retained.",
                     pause ? "Pause sync and new registrations. Keep credentials." : "Resume sync and registrations. Keep exclusions.",
                     "Only visible, recognized models are covered. Other routes may still serve.",
                     .. plan.Steps.Select(s => $"{s.Description}   {s.Alias}   {s.Id}"),
                     .. plan.Steps.Any(s => s.Siblings.Length > 0) ? new[] { "Shared aliases can still route to other models." } : []],
                    $"{verb} provider · {plan.Steps.Count(s => s.Change)} model changes", () => Apply(null));
                return;
            }
            if (action == ConnectionAction.Create && plan.Affected.Length == 0)
            {
                nav.Ask(provider.DisplayName + " API key", "", Apply, true,
                    $"Store as {plan.Name} in LiteLLM · {settings.Gateway}",
                    "Masked input · Enter connects · Esc cancels. Inference will not be tested.");
                return;
            }
            List<string> lines =
            [
                $"LiteLLM   {settings.Gateway}",
                $"{provider.DisplayName}   {plan.Name}   {plan.Lookup.Status}",
                $"Visible dependencies   {plan.Affected.Length} · inventory is key-scoped",
                .. plan.Affected.Select(r => $"{r.Alias}   {r.Id}   {r.Model}")
            ];
            if (action == ConnectionAction.Inspect)
            {
                lines.Insert(0, plan.DeletionGate);
                nav.Message("Credential access and dependencies", [.. lines]);
                return;
            }
            string label = action switch
            {
                ConnectionAction.Associate => "Use this name for new models",
                ConnectionAction.Create => "Create credential",
                ConnectionAction.Replace => "Update provider key",
                _ => throw new ConfigurationError("Unsupported credential action.")
            };
            if (action is ConnectionAction.Associate or ConnectionAction.Create)
                lines.Add("Supported models sync automatically unless excluded. Public aliases stay unchanged.");
            if (action == ConnectionAction.Replace)
                lines.Add("All uses of this credential will change, including excluded or hidden models.");

            nav.Confirm(label + "?", [.. lines], label, () =>
            {
                if (action is ConnectionAction.Create or ConnectionAction.Replace)
                    nav.Ask("Provider API key", "", Apply, true, "Masked input · Enter sends to LiteLLM only.",
                        "A later lookup verifies the name. Inference remains untested.");
                else Apply(null);
            });
        });
    }
}
