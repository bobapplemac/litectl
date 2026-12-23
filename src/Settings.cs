using System.Globalization;
using System.Text;
using System.Text.Json;
using Tomlyn;
using Tomlyn.Model;

namespace Litectl;

internal sealed record Setting(string Key, object Default, string Help, int Min = 0, int Max = 0)
{
    internal string Section => Key.Split('.')[0];
    internal string Name => Key.Split('.')[1];
}

internal sealed class Settings
{
    public static readonly Setting[] Definitions =
    [
        new("litellm.base_url", "http://localhost:4000", "LiteLLM management URL. Use HTTPS or a trusted private endpoint."),
        new("litellm.management_key", "", "Dedicated management key or a single environment reference. Keep this file private (0600)."),
        new("naming.include_lab", true, "Include the lab in new or explicitly renamed LiteLLM model paths. Sync preserves existing aliases."),
        new("sync.provider_suffix", "always", "Append the provider to LiteLLM display names. Choose always or duplicates."),
        new("sync.expose_temperature", false, "Advertise temperature when published by the upstream and thinking is optional. Does not set a sampling value."),
        new("sync.auto_disable_missing_models", true, "Disable missing or expired routes and confirmed outages. Restore verified catalog returns and recovered outages."),
        new("sync.auto_remove_retired_models", false, "Permanently remove included models only on explicit confirmed retirement. Applies to scheduled sync."),
        new("sync.missing_model_confirmations", 1, "Consecutive qualifying absences before blocking.", 1, 100),
        new("cache.refresh_interval_hours", 24, "Browsing cache lifetime in hours. Sync always fetches fresh data.", 1, 8760),
        new("schedule.enabled", false, "Desired cron status. Only an explicit action in Settings installs a job."),
        new("schedule.cron", "0 3 * * *", "Five cron time fields in host local time."),
        new("updates.check_automatically", true, "Check for updates in the console. Never auto-install."),
        new("logging.level", "Info", "Trace, Debug, Info, Warn, Error, Fatal or Off."),
        new("logging.file_enabled", false, "Write rotated logs below logs/."),
        new("appearance.accent", "cyan", "Accent color. Choose cyan, blue, magenta, green, yellow or white.")
    ];

    private readonly Dictionary<string, object> values;
    public string FilePath { get; }
    public string DirectoryPath => Path.GetDirectoryName(FilePath)!;
    public string Providers => Path.Combine(DirectoryPath, "providers");
    public string Gateway => new Uri(Get<string>("litellm.base_url")).AbsoluteUri.TrimEnd('/');
    public string Scope => Disk.Hash(Gateway);
    public string Data => Path.Combine(DirectoryPath, "data");
    public string Cache => Path.Combine(DirectoryPath, "cache", Scope);
    public string StateFile => Path.Combine(Data, Scope + ".json");
    public bool Configured => Get<string>("litellm.management_key").Length != 0;
    public bool IncludeLab => Get<bool>("naming.include_lab");
    public string ProviderSuffix => Get<string>("sync.provider_suffix");
    public bool ExposeTemperature => Get<bool>("sync.expose_temperature");
    public bool AutoDisable => Get<bool>("sync.auto_disable_missing_models");
    public bool AutoRemoveRetired => Get<bool>("sync.auto_remove_retired_models");
    public int Threshold => Get<int>("sync.missing_model_confirmations");
    public TimeSpan CacheLifetime => TimeSpan.FromHours(Get<int>("cache.refresh_interval_hours"));
    public string Accent => Get<string>("appearance.accent");
    public string Schedule => Get<string>("schedule.cron");

    public T Get<T>(string key) => (T)values[key];

    private Settings(string file, Dictionary<string, object> raw)
    {
        FilePath = file;
        values = raw;
        Validate();
    }

    internal Dictionary<string, JsonElement> Export() =>
        values.ToDictionary(p => p.Key, p => JsonSerializer.SerializeToElement(p.Value));

    internal static Settings Import(string path, Dictionary<string, JsonElement> saved)
    {
        if (saved.Count != Definitions.Length) throw new ConfigurationError("Incomplete backup settings.");
        var values = new Dictionary<string, object>();
        foreach (var item in Definitions)
        {
            if (!saved.TryGetValue(item.Key, out var value)) throw new ConfigurationError("Missing backup setting.");
            values[item.Key] = value.ValueKind switch
            {
                JsonValueKind.Number => value.GetInt32(),
                JsonValueKind.True or JsonValueKind.False => value.GetBoolean(),
                JsonValueKind.String => value.GetString()!,
                _ => throw new ConfigurationError("Invalid backup setting.")
            };
        }
        return new(path, values);
    }

    private void Validate()
    {
        foreach (var setting in Definitions)
        {
            var value = values[setting.Key];
            if (value.GetType() != setting.Default.GetType() || value is int n && (n < setting.Min || n > setting.Max))
                throw new ConfigurationError($"Invalid type or range for {setting.Key}.");
        }
        if (!ProviderManifest.IsHttpUrl(Get<string>("litellm.base_url")))
            throw new ConfigurationError("Use an HTTPS gateway URL or an explicit private HTTP address, without credentials, query or fragment.");
        var key = Get<string>("litellm.management_key");
        if (key.Any(char.IsControl) || key.Trim() != key || key.Contains("${") && !Variables.IsSecretReference(key))
            throw new ConfigurationError("Invalid management key or environment reference.");
        if (!Cron.Valid(Schedule)) throw new ConfigurationError("Invalid schedule. Use five numeric cron fields.");
        if (ProviderSuffix is not ("always" or "duplicates"))
            throw new ConfigurationError("Set sync.provider_suffix to always or duplicates.");
        if (Accent is not ("cyan" or "blue" or "magenta" or "green" or "yellow" or "white"))
            throw new ConfigurationError("Unknown appearance accent.");
        try { NLog.LogLevel.FromString(Get<string>("logging.level")); }
        catch (ArgumentException) { throw new ConfigurationError("Invalid logging level."); }
    }

    public string ManagementKey(Func<string, string?> environment)
    {
        if (!Configured) throw new ConfigurationError("Open litectl interactively to set up a gateway first.");
        var key = Get<string>("litellm.management_key");
        string result = Variables.IsSecretReference(key) ? Variables.Expand(key, environment) : key;
        if (string.IsNullOrWhiteSpace(result) || result.Any(char.IsControl) || result != result.Trim())
            throw new ConfigurationError("Management key is invalid.");
        return result;
    }

    public Settings With(string name, object value)
    {
        if (!values.ContainsKey(name)) throw new ConfigurationError("Unknown setting.");
        return new(FilePath, new Dictionary<string, object>(values) { [name] = value });
    }

    public static Settings Defaults(string path) => new(Path.GetFullPath(path), Definitions.ToDictionary(d => d.Key, d => d.Default));

    public static Settings Load(string? config)
    {
        var settings = Defaults(config ?? Path.Combine(AppContext.BaseDirectory, "settings.toml"));
        string source;
        try { source = File.ReadAllText(settings.FilePath); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            if (config != null) throw new ConfigurationError("The requested configuration file is missing.");
            return settings;
        }
        var syntax = Toml.Parse(source);
        if (syntax.HasErrors) throw new ConfigurationError("Invalid settings TOML. Check quoting and section names.");
        var table = syntax.ToModel();
        foreach (var (section, items) in table)
        {
            if (items is not TomlTable entries || !Definitions.Any(d => d.Section == section))
                throw new ConfigurationError("Unknown or invalid settings section.");
            foreach (var (name, value) in entries)
            {
                string key = $"{section}.{name}";
                if (!settings.values.ContainsKey(key)) throw new ConfigurationError($"Unknown setting in [{section}].");
                settings.values[key] = value is long number && number is >= int.MinValue and <= int.MaxValue ? (int)number : value;
            }
        }
        settings.Validate();
        if (OperatingSystem.IsLinux() && settings.Configured && !Variables.IsSecretReference(settings.Get<string>("litellm.management_key"))
            && File.GetUnixFileMode(settings.FilePath) != Disk.Private)
            throw new ConfigurationError("Literal management keys require private settings. Set file permissions to 0600.");
        return settings;
    }

    public void CheckCurrent()
    {
        var current = File.Exists(FilePath) ? Load(FilePath) : Defaults(FilePath);
        if (current.Render() != Render())
            throw new ConfigurationError("Settings changed. Reopen litectl before continuing.");
    }

    public static string Example() => Defaults("settings.toml").With("litellm.management_key","${LITELLM_MANAGEMENT_KEY}").Render();

    // Serialize the original environment reference, never its resolved value.
    private string Render()
    {
        var result = new StringBuilder("# Generated by litectl. Paths use the settings file directory.\n");
        foreach (var section in Definitions.GroupBy(x => x.Section))
        {
            result.Append($"\n[{section.Key}]\n");
            foreach (var option in section)
            {
                result.Append("# ").Append(option.Help);
                if (option.Max > 0) result.Append(CultureInfo.InvariantCulture, $" Range {option.Min}–{option.Max}.");
                result.Append('\n').Append(option.Name).Append(" = ")
                    .Append(JsonSerializer.Serialize(values[option.Key])).Append('\n');
            }
        }
        return result.ToString();
    }

    // Caller holds the data lock. Only the default installer link may redirect writes.
    public void Save()
    {
        string target = FilePath;
        if (new FileInfo(FilePath).LinkTarget is string link)
        {
            var resolved = Path.GetFullPath(link, DirectoryPath);
            if (resolved != Path.Combine(Data, "settings.toml"))
                throw new ConfigurationError("Refusing to replace a custom settings symlink. Use the target path.");
            target = resolved;
        }
        Disk.Write(target, Render());
    }
}
