using System.Text.Json;
using System.Text.Json.Nodes;

namespace Litectl.Tests;

public class ProfileBackupTests : Temporary
{
    private static Task<string> NoJobs(CancellationToken token) => Task.FromResult("");
    private string Archive => Path.Combine(Folder, "copy.json");
    private Settings Target => Settings.Defaults(Path.Combine(Folder, "destination", "settings.toml"));

    [Fact]
    public async Task SingleFileRoundTripPreservesReferencesStateProvidersAndInstalledLink()
    {
        var config = Config.With("litellm.management_key", "${MY_KEY}").With("schedule.enabled", true);
        config.Save();
        var state = State.Empty(config);
        state.LabMappings.Add("zhipuai", "z-ai");
        state.Exclusions.Add("item", new(new string('x', 64), "openrouter"));
        state.Save(config);
        new ViewPreferences(HideAdded: true, ModelFilter: "blocked").Save(config);
        new SyncHistory([new(DateTimeOffset.UtcNow, "All models", true, true, 2, 1, 1, 0, ["Changed"])]).Save(config);
        var manifest = ProviderFiles.BuiltIns()["openrouter"].Unresolved;
        Disk.Write(Path.Combine(config.Providers, "custom.jsonc"), manifest);
        Disk.Write(Path.Combine(config.Cache, "cache.json"), "ignore-cache");
        await ProfileBackup.Export(config, Archive, default);
        Assert.DoesNotContain("ignore-cache", File.ReadAllText(Archive));
        if (OperatingSystem.IsLinux()) Assert.Equal(Disk.Private, File.GetUnixFileMode(Archive));
        var target = Target;
        Disk.MakeDirectory(target.Data);
        Disk.Write(Path.Combine(target.Data, "settings.toml"), "");
        File.CreateSymbolicLink(target.FilePath, "data/settings.toml");
        var review = await ProfileBackup.Preview(target, Archive, default, NoJobs);
        Assert.DoesNotContain("MY_KEY", string.Join(' ', review.Lines));
        Assert.False(File.Exists(target.StateFile));
        var recovery = await ProfileBackup.Restore(target, review, default, NoJobs);
        Assert.True(File.Exists(recovery));
        Assert.Equal("data/settings.toml", new FileInfo(target.FilePath).LinkTarget);
        var loaded = Settings.Load(target.FilePath);
        Assert.False(loaded.Get<bool>("schedule.enabled"));
        Assert.Equal("${MY_KEY}", loaded.Get<string>("litellm.management_key"));
        Assert.Equal("z-ai", State.Load(loaded).LabMappings["zhipuai"]);
        Assert.Single(State.Load(loaded).Exclusions);
        Assert.True(ViewPreferences.Read(loaded).HideAdded);
        Assert.Single(SyncHistory.Read(loaded).Runs);
        Assert.Equal(manifest, File.ReadAllText(Path.Combine(loaded.Providers, "custom.jsonc")));
    }

    [Fact]
    public async Task BusyProfileRefusesBothOperationsAndRestoreRechecksDestination()
    {
        Config.Save();
        await ProfileBackup.Export(Config, Archive, default);
        var review = await ProfileBackup.Preview(Config, Archive, default, NoJobs);
        using (await Disk.Acquire(Config.Data, default))
        {
            var path = Path.Combine(Folder, "other.json");
            await Assert.ThrowsAsync<ConfigurationError>(() => ProfileBackup.Export(Config, path, default));
            await Assert.ThrowsAsync<ConfigurationError>(() => ProfileBackup.Restore(Config, review, default, NoJobs));
            Assert.False(File.Exists(path));
        }
        var state = State.Empty(Config);
        state.LastSync = DateTimeOffset.UtcNow;
        state.Save(Config);
        await Assert.ThrowsAsync<ConfigurationError>(() => ProfileBackup.Restore(Config, review, default, NoJobs));
        Assert.Equal(state.LastSync, State.Load(Config).LastSync);
        await Assert.ThrowsAsync<ConfigurationError>(() => ProfileBackup.Export(Config, Archive, default));
    }

    [Fact]
    public async Task BlocksUnsafePathsChangedFilesAndMismatchedScope()
    {
        Config.Save();
        await ProfileBackup.Export(Config, Archive, default);
        var review = await ProfileBackup.Preview(Target, Archive, default, NoJobs);
        File.AppendAllText(Archive, "\n");
        await Assert.ThrowsAsync<ConfigurationError>(() => ProfileBackup.Restore(Target, review, default, NoJobs));
        var doc = JsonNode.Parse(File.ReadAllText(Archive))!;
        doc["providers"]!["../escaped.json"] = ProviderFiles.BuiltIns()["openrouter"].Unresolved;
        Disk.Write(Archive, doc.ToJsonString());
        await Assert.ThrowsAsync<ConfigurationError>(() => ProfileBackup.Preview(Target, Archive, default, NoJobs));
        doc["providers"] = new JsonObject();
        doc["state"]!["scope"] = "unrelated";
        Disk.Write(Archive, doc.ToJsonString());
        await Assert.ThrowsAsync<ConfigurationError>(() => ProfileBackup.Preview(Target, Archive, default, NoJobs));
        Assert.False(File.Exists(Target.FilePath));
    }

    [Fact]
    public async Task PreviewDoesNotWriteOrShowLiteralKeyAndRefusesCron()
    {
        Config.Save();
        await ProfileBackup.Export(Config, Archive, default);
        var preview = await ProfileBackup.Preview(Target, Archive, default, NoJobs);
        Assert.DoesNotContain("synthetic-management", string.Join(' ', preview.Lines));
        Assert.False(Directory.Exists(Target.DirectoryPath));
        var job = Cron.Edit("", Target.With("schedule.enabled", true), Environment.ProcessPath!);
        await Assert.ThrowsAsync<ConfigurationError>(() => ProfileBackup.Restore(Target, preview, default, _ => Task.FromResult(job)));
        Assert.False(File.Exists(Target.FilePath));
    }
}
