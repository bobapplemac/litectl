using System.Threading.Channels;
using XenoAtom.Terminal;

namespace Litectl.ConsoleUI;

internal sealed partial class Tui
{
    private const int ModelsTab = 0, CatalogTab = 1;
    private readonly HttpClient client;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Channel<Action> events = Channel.CreateUnbounded<Action>();
    private CancellationTokenSource background = new();
    private CancellationTokenSource? operation;
    private string? busy;
    private long started;
    // One foreground operation at a time. Sample its latest immutable snapshot on the UI thread.
    private volatile WorkProgress? progress;
    private void ReportProgress(WorkProgress value) => progress = value;
    private readonly Navigation nav;
    private Settings settings;
    private ProviderFiles files = null!;
    private State state = null!;
    private string? stateError;
    private ModelApi api = null!;
    private BrowseCache cache = null!;
    private readonly Dictionary<string, Snapshot<CatalogSnapshot>> catalogs = [];
    private Snapshot<Registry> names = new(null);
    private Offering[] offers = [];
    private Binding[] deployments = [];
    private CredentialList credentials = CredentialList.Empty;
    private string? gatewayError;
    private bool online;
    private int loading;
    private bool offline;

    public Tui(Settings config, HttpClient http)
    {
        settings = config;
        client = http;
        nav = new(new(Models), new(Catalog, results: true), new(Providers), new(Preferences));
    }

    private IEnumerable<KeyValuePair<string, SyncRecord>> Suspended() => state.Deployments.Where(p =>
        !state.Pending.ContainsKey(p.Key) && (p.Value.Review != null ||
            deployments.Any(b => b.Row.Id == p.Key && b.Status == SyncStatus.Review)));

    private int PendingCount => state.Pending.Count + Suspended().Count();

    private string Status()
    {
        if (stateError != null) return stateError;
        if (gatewayError != null) return gatewayError;
        if (files.Errors.Count > 0) return files.Errors[0];
        if (PendingCount > 0) return $"{PendingCount} pending · open Models → Review issues";
        if (update?.Latest is { } latest && Releases.Number(latest) > Releases.Number(Program.Revision))
            return $"litectl {latest} available · open Settings to update";
        if (loading > 0) return $"Refreshing {loading} source{(loading == 1 ? "" : "s")} · browsing available data";
        var failed = catalogs.Where(p => p.Value.Error != null && InScope(files.Providers[p.Key].Definition, null)).Select(p => p.Key).ToArray();
        if (failed.Length > 0) return "Check Providers · " + string.Join(", ", failed);
        var source = offline ? "Offline" : online ? new Uri(settings.Gateway).Authority : "Catalog only";
        return $"{source}   {offers.Count(o => InScope(o.Provider, null))} offerings" + (online ? $"   {deployments.Count(b => b.Included)} included" : "");
    }

    public async Task<int> Run(CancellationToken token)
    {
        using var session = Terminal.Open(options: new TerminalOptions { TreatControlCAsInput = true, ImplicitStartInput = false });
        using var raw = Terminal.UseRawMode(TerminalRawModeKind.Raw);
        using var alternate = Terminal.UseAlternateScreen();
        using var hidden = Terminal.HideCursor();
        using var paste = Terminal.EnableBracketedPaste();
        await using var keys = new TerminalInput();
        using var cancellation = token.Register(() => events.Writer.TryWrite(() =>
        {
            if (operation != null) operation.Cancel();
            else nav.Handle(new(TerminalKey.Unknown, "c", Control: true));
        }));
        try
        {
            Reload(start: true);
            if (!settings.Configured)
            {
                nav.Go(CatalogTab);
                Welcome();
            }
            var input = keys.Next(lifetime.Token).AsTask();
            var ready = events.Reader.WaitToReadAsync(lifetime.Token).AsTask();
            string[]? previous = null;
            string[]? page = null;
            Task? tick = null;
            while (!nav.Quit)
            {
                var size = Terminal.Size;
                catalogWidth = size.Columns - 6;
                // Timer ticks repaint only the indicator. Rebuild lists on input or data changes.
                page ??= Frame.Render(nav, size.Columns, size.Rows, settings.Accent, Status(), AvailableUpdate);
                long now = Environment.TickCount64;
                var frame = Frame.Activity(page, size.Columns, settings.Accent, now, busy, now - started,
                    progress, operation?.IsCancellationRequested == true, loading > 0);
                Terminal.Write(Frame.Paint(frame, previous));
                Terminal.Flush();
                previous = frame;
                if (operation != null || loading > 0)
                {
                    long remaining = Frame.DialogDelay - (now - started);
                    int delay = operation != null && remaining is > 0 and < 100 ? (int)remaining : 100;
                    tick ??= Task.Delay(delay, lifetime.Token);
                    await Task.WhenAny(input, ready, tick);
                    if (tick.IsCompleted) tick = null;
                    if (!input.IsCompleted && !ready.IsCompleted) continue;
                }
                else await Task.WhenAny(input, ready);
                page = null;
                try
                {
                    if (ready.IsCompleted)
                    {
                        while (events.Reader.TryRead(out var apply)) apply();
                        ready = events.Reader.WaitToReadAsync(lifetime.Token).AsTask();
                    }
                    if (input.IsCompleted)
                    {
                        var e = await input;
                        if (e is TerminalSignalEvent { Kind: TerminalSignalKind.Break }) break;
                        input = keys.Next(lifetime.Token).AsTask();
                        if (e is TerminalResizeEvent) { previous = null; continue; }
                        // The VT decoder follows printable key events with a duplicate text run.
                        if (e is not (TerminalKeyEvent or TerminalPasteEvent or TerminalSignalEvent)) continue;
                        var key = Key.From(e);
                        if (operation == null) nav.Handle(key);
                        else if (key.Interrupt || key.Code == TerminalKey.Escape)
                        {
                            operation.Cancel();
                        }
                    }
                }
                catch (Exception e) when (e is ConfigurationError or IOException or UnauthorizedAccessException or ApiError)
                {
                    nav.Message("Could not continue", Problems.Describe(e));
                }
            }
            await SaveViews();
            return 0;
        }
        finally
        {
            nav.CancelEdit();
            lifetime.Cancel();
            operation?.Cancel();
            background.Cancel();
            Terminal.Write("\x1b[0m");
            Terminal.Flush();
            background.Dispose();
            lifetime.Dispose();
        }
    }

    private void Background<T>(Func<CancellationToken, Task<T>> work, Action<T> apply, Action<Exception> error)
    {
        loading++;
        var token = background.Token;
        _ = Task.Run(async () =>
        {
            Action finish;
            try
            {
                var value = await work(token);
                finish = () => apply(value);
            }
            catch (Exception e) { finish = () => error(e); }
            events.Writer.TryWrite(() =>
            {
                if (token.IsCancellationRequested) return;
                loading--;
                finish();
            });
        });
    }

    private void Run<T>(string label, Func<CancellationToken, Task<T>> work, Action<T> apply, Action<Exception>? failure = null)
    {
        started = Environment.TickCount64;
        progress = null;
        busy = label;
        operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var token = operation.Token;
        _ = Task.Run(async () =>
        {
            Action finish;
            try
            {
                var value = await work(token);
                finish = () => apply(value);
            }
            catch (Exception e)
            {
                finish = () =>
                {
                    if (failure != null) failure(e);
                    else nav.Message("Could not complete", Problems.Describe(e));
                };
            }
            events.Writer.TryWrite(() =>
            {
                operation.Dispose();
                operation = null;
                progress = null;
                busy = null;
                finish();
            });
        });
    }

    private void Reload(bool start = false, string? refresh = null)
    {
        background.Cancel();
        background.Dispose();
        background = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        loading = 0;
        LoadViews();
        stateError = null;
        history = SyncHistory.Read(settings);
        window = null;
        cronStatus = "Checking";
        if (settings.Configured) Background(Cron.Read, ScheduleStatus, _ => cronStatus = "Unavailable");
        try { state = State.Load(settings); }
        catch (Exception e) when (e is ConfigurationError or IOException or UnauthorizedAccessException)
        {
            state = State.Empty(settings);
            stateError = Problems.Describe(e);
        }
        files = ProviderFiles.Load(settings.Providers);
        api = new(client, settings, Environment.GetEnvironmentVariable);
        cache = new(settings, api);
        var source = cache;
        names = source.Names();
        catalogs.Clear();
        foreach (var (id, manifest) in files.Providers.Where(p => p.Value.Definition.Enabled))
            catalogs.Add(id, source.Catalog(manifest));
        Rebuild();
        if (start || offline)
        {
            online = false;
            gatewayError = null;
            deployments = [];
            credentials = CredentialList.Empty;
        }
        if (offline) return;
        CheckAutomatically();
        if (names.Stale(settings) || refresh == "*")
            Background(source.RefreshNames, result => { names = result; Rebuild(); }, e => names = names with { Error = Problems.Describe(e) });
        foreach (var (id, snapshot) in catalogs)
        {
            if (!snapshot.Stale(settings) && refresh != id && refresh != "*") continue;
            var definition = files.Providers[id];
            Background(ct => source.Refresh(definition, ct),
                result =>
                {
                    catalogs[id] = result;
                    Rebuild();
                    if (refresh == id) nav.Notice = result.Error ?? $"{definition.Definition.DisplayName} catalog refreshed";
                },
                e => catalogs[id] = snapshot with { Error = Problems.Describe(e) });
        }
        if (!settings.Configured) return;
        var reader = api;
        var known = files.Providers.Values.SelectMany(v => state.For(v.Definition).All()).Distinct().ToArray();
        Background(ct => reader.Inventory(ct), rows =>
        {
            var routes = new Routes(files, state);
            deployments = rows.Select(routes.Bind).OrderBy(x => x.Row.Alias, StringComparer.OrdinalIgnoreCase).ToArray();
            gatewayError = null;
            online = true;
        }, e =>
        {
            gatewayError = Problems.Describe(e);
            online = false;
            deployments = [];
            if (start) ConnectionFailed(gatewayError);
        });
        Background(ct => reader.Discover(known, ct), result => credentials = result,
            e => gatewayError = Problems.Describe(e));
    }

    private void Rebuild()
    {
        var resolver = new Resolver(names.Data ?? Registry.Empty, catalogs.GetValueOrDefault("openrouter")?.Data);
        offers = catalogs.Where(p => p.Value.Data != null)
            .SelectMany(p => resolver.List(files.Providers[p.Key].Definition, p.Value.Data!))
            .Select(o => state.Apply(o) with { IncludeLab = settings.IncludeLab }).OrderBy(x => x.Name.Title, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
