using System.Text.Json;

namespace Litectl;

// One gateway per backup. Never resolve references or include responses, caches or host jobs.
internal sealed record ProfileBackup(int Version, DateTimeOffset Created, Dictionary<string, JsonElement> Configuration,
    State State, Dictionary<string, string> Providers, SyncHistory History, ViewPreferences Views)
{
    private const int Limit = 32 * 1024 * 1024;

    private static ProfileBackup Capture(Settings settings)
    {
        settings.CheckCurrent();
        var providers = new Dictionary<string, string>();
        foreach (var directory in new[] { settings.Providers, settings.Data, Path.Combine(settings.Data, "history"),
            Path.Combine(settings.Data, "views"), Path.Combine(settings.Data, "backups") })
            if (new DirectoryInfo(directory).LinkTarget != null)
                throw new ConfigurationError("Use local data and provider directories for backup and restore.");
        if (Directory.Exists(settings.Providers))
            foreach (string path in Directory.EnumerateFiles(settings.Providers).Order(StringComparer.Ordinal))
            {
                if (Path.GetExtension(path).ToLowerInvariant() is not (".json" or ".jsonc")) continue;
                if (new FileInfo(path).LinkTarget != null) throw new ConfigurationError("Provider links cannot be backed up.");
                providers.Add(Path.GetFileName(path), File.ReadAllText(path));
            }
        return new(1, DateTimeOffset.UtcNow, settings.Export(), State.Load(settings), providers,
            SyncHistory.Read(settings, strict: true), ViewPreferences.Read(settings, strict: true));
    }

    private Settings Validate(string target)
    {
        if (Version != 1 || !History.Valid || !Views.Valid()) throw new JsonException();
        var config = Settings.Import(target, Configuration);
        State.Validate(config);
        HashSet<string> ids = [];
        foreach (var (name, source) in Providers)
        {
            if (string.IsNullOrEmpty(name) || name != Path.GetFileName(name) || name.Contains('\\') || name.Any(char.IsControl)
                || Path.GetExtension(name).ToLowerInvariant() is not (".json" or ".jsonc") ||
                !ids.Add(ProviderManifest.Parse(source).Definition.Id)) throw new JsonException();
        }
        return config;
    }

    private void Write(string path)
    {
        var json = JsonSerializer.Serialize(this, Disk.Json);
        if (System.Text.Encoding.UTF8.GetByteCount(json) > Limit) throw new ConfigurationError("Backup exceeds 32 MiB.");
        Disk.Write(path, json, overwrite: false);
    }

    public static async Task Export(Settings settings, string path, CancellationToken token)
    {
        path = Path.GetFullPath(path);
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || File.Exists(path) ||
            path.StartsWith(settings.Providers + "/") || path.StartsWith(settings.Data + "/") || path == settings.FilePath)
            throw new ConfigurationError("Choose a new .json file outside data and providers.");
        using var file = await Disk.Acquire(settings.Data, token, timeoutMs: 0);
        var snapshot = Capture(settings);
        snapshot.Validate(settings.FilePath);
        snapshot.Write(path);
    }

    internal sealed record Review(string File, string Digest, string Previous, string[] Lines);

    private static (ProfileBackup Data, Settings Next, string Digest) Read(string path, Settings current)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.LinkTarget != null || file.Length > Limit ||
            OperatingSystem.IsLinux() && File.GetUnixFileMode(path) != Disk.Private)
            throw new ConfigurationError("Use a private regular backup file (0600, up to 32 MiB).");
        (ProfileBackup Data, Settings Next, string Digest) result;
        try
        {
            string raw = File.ReadAllText(path);
            var data = JsonSerializer.Deserialize<ProfileBackup>(raw, Disk.Json) ?? throw new JsonException();
            var config = data.Validate(current.FilePath).With("schedule.enabled", false);
            result = (data, config, Disk.Hash(raw));
        }
        catch (Exception e) when (e is not (IOException or UnauthorizedAccessException))
        {
            throw new ConfigurationError("Invalid or incompatible backup. Verify the gateway, settings, state and provider files.");
        }
        if (current.Scope != result.Next.Scope && (current.Configured || File.Exists(result.Next.StateFile)
            || File.Exists(SyncHistory.FileFor(result.Next)) || File.Exists(ViewPreferences.FileFor(result.Next))))
            throw new ConfigurationError("Different gateway. Restore to an unconfigured profile.");
        return result;
    }

    private string Fingerprint() => Disk.Hash(JsonSerializer.Serialize(this with { Created = default }, Disk.Json));

    private static async Task CheckDestination(Settings settings, CancellationToken token, Func<CancellationToken, Task<string>> readCron)
    {
        if (settings.Get<bool>("schedule.enabled") || Cron.Status(settings, Environment.ProcessPath!, await readCron(token)) != "Off")
            throw new ConfigurationError("Disable automatic sync before restoring.");
        if (new FileInfo(settings.FilePath).LinkTarget is string link &&
            Path.GetFullPath(link, settings.DirectoryPath) != Path.Combine(settings.Data, "settings.toml"))
            throw new ConfigurationError("Cannot restore through a custom settings link.");
        if (State.Load(settings).Pending.Count != 0)
            throw new ConfigurationError("Resolve pending actions before replacing this profile.");
    }

    public static async Task<Review> Preview(Settings settings, string path, CancellationToken token, Func<CancellationToken, Task<string>> readCron)
    {
        path = Path.GetFullPath(path);
        var (data, next, digest) = Read(path, settings);
        // Preview must also work on an empty installation without creating a lock file.
        using var file = File.Exists(Path.Combine(settings.Data, "litectl.lock"))
            ? await Disk.Acquire(settings.Data, token, timeoutMs: 0) : null;
        await CheckDestination(settings, token, readCron);
        var prior = Capture(settings);
        prior.Validate(settings.FilePath);
        return new(path, digest, prior.Fingerprint(), [
            $"Gateway   {next.Gateway}", $"Created   {data.Created:u}",
            $"{data.State.Deployments.Count} models with history · {data.State.Exclusions.Count} excluded · {data.State.Pending.Count} pending",
            $"Replace settings, local state and {prior.Providers.Count} provider files with {data.Providers.Count} from backup.",
            $"Automatic retirement removal   {(next.AutoRemoveRetired ? "On" : "Off")}",
            "Trust the source before importing provider files. Existing files will be backed up.",
            "No LiteLLM changes. Automatic sync stays off. Review a dry run before enabling it."]);
    }

    public static async Task<string> Restore(Settings settings, Review review, CancellationToken token, Func<CancellationToken, Task<string>> readCron)
    {
        using var file = await Disk.Acquire(settings.Data, token, timeoutMs: 0);
        await CheckDestination(settings, token, readCron);
        var (incoming, next, digest) = Read(review.File, settings);
        var prior = Capture(settings);
        if (review.Digest != digest || review.Previous != prior.Fingerprint())
            throw new ConfigurationError("Backup or destination changed. Preview again.");
        string recovery = Path.Combine(settings.Data, "backups", Guid.NewGuid().ToString("N") + ".json");
        prior.Validate(settings.FilePath);
        token.ThrowIfCancellationRequested();
        prior.Write(recovery);
        try
        {
            incoming.Apply(next, prior);
        }
        catch
        {
            try { prior.Apply(settings, incoming); }
            catch { throw new ConfigurationError("Restore interrupted. Recover from " + recovery); }
            throw new ConfigurationError("Restore failed. Original profile restored from " + recovery);
        }
        return recovery;
    }

    private void Apply(Settings config, ProfileBackup previous)
    {
        foreach (var (name, source) in Providers) Disk.Write(Path.Combine(config.Providers, name), source);
        foreach (var name in previous.Providers.Keys.Except(Providers.Keys)) File.Delete(Path.Combine(config.Providers, name));
        State.Save(config);
        (History with { ScheduleSince = null }).Save(config);
        Views.Save(config);
        config.Save();
    }
}
