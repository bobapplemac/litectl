using System.CommandLine;
using System.Reflection;
using System.Text.Json;
using Litectl.ConsoleUI;

namespace Litectl;

internal static class Program
{
    public static readonly string Revision = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
    public static Task<int> Main(string[] args) => Run(args, Console.Out, Console.Error);

    internal static RootCommand Commands(TextWriter output, HttpMessageHandler? handler = null,
        Func<string, string?>? environment = null)
    {
        var root = new RootCommand("Browse models and manage selected LiteLLM deployments. Run with no arguments for the console.");
        var config = new Option<string?>("--config") { Description = "Use this settings.toml file.", Recursive = true };
        var dry = new Option<bool>("--dry-run") { Description = "Preview live changes without writing anything." };
        root.Options.Add(config);
        root.SetAction(async (parse, token) =>
        {
            if (Console.IsInputRedirected || Console.IsOutputRedirected)
                throw new ConfigurationError("The console requires an interactive terminal. Use --help for commands.");
            var settings = Settings.Load(parse.GetValue(config));
            using var client = ModelApi.OpenClient(handler);
            using var logging = Logging.Open(settings, allowFiles: true, terminal: true);
            logging.GetLogger("console").Debug("Console opened.");
            var console = new Tui(settings, client);
            int result = await console.Run(token);
            if (console.InstallRevision is { } requested)
                return await new Releases(client, Revision).Update(false, requested, output, token);
            return result;
        });

        void Command(string name, string description)
        {
            var cmd = new Command(name, description);
            var json = new Option<bool>("--json") { Description = "Emit one JSON result on standard output." };
            cmd.Options.Add(json);
            if (name == "sync") cmd.Options.Add(dry);
            cmd.SetAction(async (parse, token) =>
            {
                bool preview = name == "sync" && parse.GetValue(dry);
                var settings = Settings.Load(parse.GetValue(config));
                using var logging = Logging.Open(settings, allowFiles: name == "sync" && !preview, terminal: false);
                using var client = ModelApi.OpenClient(handler);
                var manager = new Manager(settings, new(client, settings, environment ?? Environment.GetEnvironmentVariable));
                var report = name switch
                {
                    "status" => manager.Status(),
                    "doctor" => await manager.Doctor(token),
                    _ => Report.Reconcile(await manager.Sync(preview, null, token, scheduled: Environment.GetEnvironmentVariable("LITECTL_SCHEDULED") == "1"), preview)
                };
                if (name == "sync")
                {
                    var log = logging.GetLogger("sync");
                    if (report.Success) log.Info(report.Summary);
                    else log.Warn(report.Summary);
                }
                Print(report, output, parse.GetValue(json));
                return report.Success ? 0 : 1;
            });
            root.Subcommands.Add(cmd);
        }
        Command("sync", "Refresh supported deployments except those excluded from sync.");
        Command("status", "Read local state and cache freshness without contacting the gateway.");
        Command("doctor", "Run read-only configuration, installation and LiteLLM checks.");

        var backup = new Command("backup", "Export a private JSON profile including any literal management key.");
        var destination = new Argument<string>("file") { Description = "New .json file in a secure location." };
        backup.Arguments.Add(destination);
        backup.SetAction(async (parse, token) =>
        {
            var path = Path.GetFullPath(parse.GetValue(destination)!);
            await ProfileBackup.Export(Settings.Load(parse.GetValue(config)), path, token);
            output.WriteLine($"Saved private plaintext backup (0600) · {Frame.Plain(path)}");
        });
        root.Subcommands.Add(backup);

        var restore = new Command("restore", "Preview and confirm replacing the local profile from a trusted JSON backup.");
        var source = new Argument<string>("file") { Description = "Private backup file (0600)." };
        var previewOnly = new Option<bool>("--dry-run") { Description = "Validate and preview without restoring." };
        restore.Arguments.Add(source);
        restore.Options.Add(previewOnly);
        restore.SetAction(async (parse, token) =>
        {
            var settings = Settings.Load(parse.GetValue(config));
            static Task<string> Jobs(CancellationToken ct) => File.Exists("/usr/bin/crontab") ? Cron.Read(ct) : Task.FromResult("");
            var review = await ProfileBackup.Preview(settings, parse.GetValue(source)!, token, Jobs);
            foreach (var line in review.Lines) output.WriteLine(Frame.Plain(line));
            if (parse.GetValue(previewOnly)) return;
            if (Console.IsInputRedirected || Console.IsOutputRedirected) throw new ConfigurationError("Restore requires an interactive terminal.");
            output.Write("Type restore to replace this profile: ");
            if (Console.ReadLine() != "restore") throw new ConfigurationError("Restore cancelled.");
            var recovery = await ProfileBackup.Restore(settings, review, token, Jobs);
            output.WriteLine("Restored. Previous profile saved in " + Frame.Plain(recovery));
        });
        root.Subcommands.Add(restore);

        var update = new Command("update", "Install a GitHub release for this architecture.");
        var check = new Option<bool>("--check") { Description = "Report the highest stable revision without installing." };
        var revision = new Option<string?>("--revision") { Description = "Select an existing published revision, such as r42." };
        update.Options.Add(check);
        update.Options.Add(revision);
        update.SetAction(async (parse, token) =>
        {
            using var client = ModelApi.OpenClient(handler);
            return await new Releases(client, Revision).Update(parse.GetValue(check), parse.GetValue(revision), output, token);
        });
        root.Subcommands.Add(update);
        return root;
    }

    public static async Task<int> Run(string[] args, TextWriter output, TextWriter error, HttpMessageHandler? handler = null,
        Func<string, string?>? environment = null)
    {
        var root = Commands(output, handler, environment);
        try
        {
            // Activation probes --version before the installer commits the ownership marker.
            if (Environment.ProcessPath == "/opt/litectl/litectl" && Environment.UserName == "root"
                && args is not ["--version"] && !File.ReadAllText("/opt/litectl/.litectl").StartsWith("0 ", StringComparison.Ordinal))
                throw new ConfigurationError("Run litectl as the designated runtime user without sudo.");
            var result = root.Parse(args);
            if (result.Errors.Count > 0)
                throw new ConfigurationError("Invalid arguments. See litectl --help.");
            return await result.InvokeAsync(new InvocationConfiguration
            {
                Output = output, Error = error, EnableDefaultExceptionHandler = false
            });
        }
        catch (Exception e)
        {
            string message = Frame.Plain(Problems.Describe(e));
            error.WriteLine(message);
            if (args.Contains("--json"))
                Print(new(args.FirstOrDefault(a => a is "status" or "doctor" or "sync") ?? "litectl", false,
                    message, [], args.Contains("--dry-run")), output, true);
            return e is OperationCanceledException ? 130 : 1;
        }
    }

    internal static void Print(Report report, TextWriter output, bool json)
    {
        if (json)
        {
            output.WriteLine(JsonSerializer.Serialize(report, Disk.Json));
            return;
        }
        output.WriteLine(Frame.Plain(report.Summary));
        foreach (var item in report.Results)
        {
            string status = item.Success ? "" : "FAILED ";
            string source = item.Provider.Length > 0 ? item.Provider + " " : "";
            string evidence = item.Absences.HasValue ? $" · absences {item.Absences}" : "";
            output.WriteLine(Frame.Plain($"{status}{source}{item.Target}   {item.Result}{evidence}"));
            foreach (var line in Tui.Differences(item.Changes ?? [])) output.WriteLine("  " + Frame.Plain(line));
            foreach (var note in item.Notes ?? []) output.WriteLine("  " + Frame.Plain(note));
        }
    }
}
