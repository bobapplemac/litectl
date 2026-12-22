using System.Text.Json;

namespace Litectl.Tests;

public class CommandTests : ManagerTests
{
    private async Task<(int Code, JsonElement Json, string Error)> Command(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = await Program.Run([.. args, "--config", Config.FilePath, "--json"], output, error, Gateway, _ => null);
        return (code, JsonSerializer.Deserialize<JsonElement>(output.ToString()), error.ToString());
    }

    [Fact]
    public async Task FirstRunDistinguishesEmptyInventoryFromDeniedAccess()
    {
        var empty = await Command("sync", "--dry-run");
        Assert.Equal(0, empty.Code);
        Assert.Empty(empty.Json.GetProperty("results").EnumerateArray());
        Assert.Equal("GET /model/info", Assert.Single(Gateway.Calls));
        Gateway.Instead = _ => FakeGateway.Json(new { }, System.Net.HttpStatusCode.Forbidden);
        var denied = await Command("sync", "--dry-run");
        Assert.NotEqual(0, denied.Code);
        Assert.False(denied.Json.GetProperty("success").GetBoolean());
        Assert.Empty(Gateway.Writes);
        Assert.False(File.Exists(Config.StateFile));
    }

    [Fact]
    public async Task StatusIsOfflineAndDoctorDoesNotTestWrites()
    {
        Gateway.Add("a");
        await Act(new(ActionKind.Rename, "a"));
        Gateway.Calls.Clear();
        var status = await Command("status");
        Assert.Equal(0, status.Code);
        Assert.Contains("1 with history", status.Json.GetProperty("summary").GetString());
        Assert.Empty(Gateway.Calls);
        Gateway.DenyListing = true;
        var doctor = await Command("doctor");
        Assert.Equal(0, doctor.Code);
        Assert.Empty(Gateway.Writes);
        Assert.Contains("Untested", doctor.Json.GetRawText());
        Assert.Contains("Denied", doctor.Json.GetRawText());
        Assert.DoesNotContain("ignored-secret", doctor.Json.GetRawText());
    }

    [Fact]
    public async Task JsonIncludesBothPartialOutcomesAndPreviewCreatesNoLog()
    {
        Gateway.Add("a");
        Gateway.Add("b", "other", FakeGateway.Unrelated);
        await Act(new(ActionKind.Rename, "a"));
        await Act(new(ActionKind.Rename, "b"));
        Gateway.Rows.Remove("b");
        Config.With("logging.file_enabled", true).Save();
        var preview = await Command("sync", "--dry-run");
        Assert.NotEqual(0, preview.Code);
        Assert.True(preview.Json.GetProperty("dryRun").GetBoolean());
        Assert.Equal(2, preview.Json.GetProperty("results").GetArrayLength());
        Assert.False(Directory.Exists(Path.Combine(Folder, "logs")));
        var run = await Command("sync");
        Assert.NotEqual(0, run.Code);
        Assert.False(run.Json.GetProperty("success").GetBoolean());
        var path = Assert.Single(Directory.GetFiles(Path.Combine(Folder, "logs")));
        Assert.DoesNotContain("synthetic-management", File.ReadAllText(path));
    }

    [Fact]
    public async Task HelpAndUpdaterChecksIgnoreMissingSettings()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, await Program.Run(["sync", "--config", "/no/such/settings", "--help"], output, error, Gateway));
        Assert.Contains("--dry-run", output.ToString());
        Assert.Empty(Gateway.Calls);
        Gateway.Instead = _ => FakeGateway.Json(new[] { new { tag_name = "r7", draft = false, prerelease = false } });
        Assert.Equal(0, await Program.Run(["update", "--check", "--config", "/no/such/settings"], output, error, Gateway));
        Assert.Contains("r7", output.ToString());
        Assert.NotEqual(0, await Program.Run(["update", "--check", "--revision", "r9"], output, error, Gateway));
        Assert.Single(Gateway.Calls);
    }

    [Fact]
    public async Task InvalidArgumentsAndSettingsCannotEchoSecrets()
    {
        const string secret = "avoid-echoing-this";
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.NotEqual(0, await Program.Run(["--password", secret], output, error, Gateway));
        Assert.DoesNotContain(secret, error.ToString());
        File.WriteAllText(Config.FilePath, "[litellm]\nmanagement_key=\"" + secret);
        var result = await Command("status");
        Assert.NotEqual(0, result.Code);
        Assert.DoesNotContain(secret, result.Json.GetRawText() + result.Error);
    }
}
