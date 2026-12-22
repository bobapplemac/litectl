namespace Litectl.ConsoleUI;

internal sealed partial class Tui
{
    private void ConnectionMenu(ProviderDefinition provider)
    {
        var parent = nav.Page;
        string name = state.For(provider).Primary;
        void Choose(string selected) => ReviewConnection(provider, selected, ConnectionAction.Associate, parent);
        nav.Push(() => new("Connect " + provider.DisplayName,
            [
                new("existing", "Select a LiteLLM credential", () => nav.Push(() => new("Known credentials",
                    credentials.Names.Values.Where(c => c.Status == Access.Verified).OrderBy(c => c.Name)
                        .Select(c => new Choice(c.Name, c.Name + "   " + c.Adapter, () => Choose(c.Name))),
                    ["Listing " + credentials.Listing + " · use exact lookup for another name."]), results: true)),
                new("name", "Verify an existing credential by name", () => nav.Ask("Existing LiteLLM credential", name, Choose)),
                new("create", "Create a new LiteLLM credential", () => nav.Ask("New LiteLLM credential name", name,
                    selected => ReviewConnection(provider, selected, ConnectionAction.Create, parent)))
            ], ["Existing routes keep their credentials and sync unless excluded."]));
    }

    private void ReviewConnection(ProviderDefinition provider, string name, ConnectionAction action, Page parent)
    {
        var manager = Management();
        Run("Checking credential and dependencies", ct => manager.Connection(provider.Id, name, action, ct), plan =>
        {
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
                ConnectionAction.Associate => "Use this name for new deployments",
                ConnectionAction.Create => "Create credential",
                ConnectionAction.Replace => "Update provider key",
                _ => $"Disconnect and pause sync for {plan.SyncTargets.Length} deployments"
            };
            if (action == ConnectionAction.Disconnect)
                lines.Add("Keep all deployments and credentials. Reconnecting resumes sync except for excluded deployments.");
            if (action is ConnectionAction.Associate or ConnectionAction.Create)
                lines.Add("Supported deployments sync automatically unless excluded. Public aliases stay unchanged.");
            if (action == ConnectionAction.Replace)
                lines.Add("All uses of this credential will change, including excluded or hidden deployments.");

            void Apply(string? secret) => Run("Checking dependencies and saving", ct => manager.Connect(plan, secret, ct),
                outcomes => { nav.PopTo(parent); Finished(outcomes); }, FailedWrite);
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
