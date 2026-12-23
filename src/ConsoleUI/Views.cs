using System.Text;
using System.Text.Json;
using XenoAtom.Terminal;

namespace Litectl.ConsoleUI;

internal sealed partial class Tui
{
    private string? viewScope;
    private ViewPreferences savedViews = new();
    private DeploymentOrder modelOrder;
    private string modelFilter = "all";

    private void LoadViews()
    {
        if (settings.Scope == viewScope) return;
        viewScope = settings.Scope;
        var v = savedViews = ViewPreferences.Read(settings);
        catalogSort = v.CatalogSort;
        providerSort = v.ProviderSort;
        labFilter = v.Lab;
        providerFilter = v.Provider;
        hideAdded = v.HideAdded;
        dynamicOnly = v.DynamicOnly;
        connectedOnly = v.ConnectedOnly;
        minimumContext = v.MinimumContext;
        maximumPrice = v.MaximumPrice;
        capabilities.Clear();
        capabilities.UnionWith(v.Capabilities ?? []);
        modelOrder = (DeploymentOrder)v.ModelSort;
        modelFilter = v.ModelFilter;
    }

    private async Task SaveViews()
    {
        if (settings.Scope != viewScope) return;
        var next = new ViewPreferences(catalogSort, providerSort, labFilter, providerFilter, hideAdded, dynamicOnly,
            connectedOnly, minimumContext, maximumPrice, capabilities.Count == 0 ? null : capabilities.Order().ToArray(),
            (int)modelOrder, modelFilter);
        string original = JsonSerializer.Serialize(savedViews);
        if (JsonSerializer.Serialize(next) == original) return;
        try
        {
            using var lease = await Disk.Acquire(settings.Data, default, timeoutMs: 0);
            settings.CheckCurrent();
            if (JsonSerializer.Serialize(ViewPreferences.Read(settings)) == original) next.Save(settings);
        }
        catch (Exception e) when (e is ConfigurationError or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("View preferences could not be saved.");
        }
    }

    internal static string ClipboardSequence(string path) =>
        "\x1b]52;c;" + Convert.ToBase64String(Encoding.UTF8.GetBytes(Frame.Plain(path))) + "\x07";

    private void CopyPath(string path)
    {
        Terminal.Write(ClipboardSequence(path));
        nav.Notice = "Sent path to terminal clipboard (OSC 52) · " + path;
    }
}
