using System.Text.Json;
using System.Text.Json.Nodes;

namespace Litectl.Tests;

public class OpenUncensoredTests : ManagerTests
{
    private const string Id = "openuncensored";
    private const string Route = "example-uncensored";
    private static object Host(string name, bool tools, string status = "online", bool configured = true) =>
        new { name, status, configured, supports_tools = tools, supports_streaming = true,
            pricing = new { known = true, input_per_mtok = 1, output_per_mtok = 2 } };
    private static JsonObject Entry(bool available, params object[] providers) =>
        JsonSerializer.SerializeToNode(new { id = Route, available, providers })!.AsObject();

    private void Setup(JsonObject listing, JsonObject detail, bool stale = false)
    {
        Gateway.Add("a", credential: Id);
        Gateway.Credentials.Add(Id);
        Gateway.Params("a")["model"] = Route;
        Gateway.Params("a")["custom_llm_provider"] = "custom_openai";
        Gateway.Params("a")["api_base"] = "https://api.openuncensored.com/v1";
        Gateway.Models = new JsonArray(listing);
        Gateway.Instead = request =>
        {
            if (request.RequestUri!.AbsolutePath != "/v1/models/" + Route) return null;
            var response = FakeGateway.Json(detail);
            if (stale) response.Headers.Age = TimeSpan.FromMinutes(2);
            return response;
        };
    }

    [Fact]
    public async Task MixedHostsUseToolsAndNeverInferEffort()
    {
        var row = Entry(true, Host("a", false), Host("b", true, "offline"));
        Setup(row, row);
        var outcome = Assert.Single(await Manager.Sync(false, null, default));
        Assert.True(outcome.Success, outcome.Result);
        var info = Gateway.Get("a").Info;
        Assert.True(info.GetProperty("supports_function_calling").GetBoolean());
        Assert.True(info.GetProperty("supports_tool_choice").GetBoolean());
        Assert.Equal(["stream", "tool_choice", "tools"], Metadata.Strings(info.GetProperty(SupportedParameters.Field)));
        Assert.False(info.TryGetProperty("reasoning_effort_levels", out _));
        Assert.False(Gateway.Get("a").Blocked);
    }

    [Fact]
    public void ThinkingHasNoEffortSelectorAndIgnoresUnconfiguredTools()
    {
        var row = Entry(true, Host("a", false), Host("b", true, configured: false));
        row["id"] = Route + "-thinking";
        var provider = ProviderFiles.BuiltIns()[Id].Definition;
        var model = Catalog.Normalize(provider, JsonSerializer.SerializeToElement(new { data = new[] { row } })).Models.Single();
        var exact = OpenUncensored.Details(model, JsonSerializer.SerializeToElement(row), true);
        var fields = Changes.Build(null, null, exact).Desired;
        Assert.True(fields["supports_reasoning"].GetBoolean());
        Assert.Empty(Metadata.Strings(fields["reasoning_effort_levels"]));
        Assert.False(fields["supports_function_calling"].GetBoolean());
        Assert.Equal(["stream"], Metadata.Strings(fields[SupportedParameters.Field]));
    }

    [Fact]
    public async Task ConfirmedOutageBlocksButNeverDeletesOrEnables()
    {
        var row = Entry(false, Host("a", true, "offline"));
        Setup(row, row);
        var settings = Config.With("sync.auto_remove_retired_models", true);
        settings.Save();
        var manager = new Manager(settings, Api);
        var preview = await manager.Sync(true, null, default);
        Assert.Contains("disable", Assert.Single(preview).Result);
        Assert.Empty(Gateway.Writes);
        Assert.True(Assert.Single(await manager.Sync(false, null, default, preview)).Success);
        Assert.True(Gateway.Get("a").Blocked);
        Assert.Equal("PATCH /model/a/update", Assert.Single(Gateway.Writes));
        await manager.Sync(false, null, default);
        Assert.True(Gateway.Get("a").Info.GetProperty("supports_function_calling").GetBoolean());
        row["available"] = true;
        row["providers"]![0]!["status"] = "online";
        Assert.Contains("Returned", Assert.Single(await manager.Sync(false, null, default)).Result);
        Assert.True(Gateway.Get("a").Blocked);
    }

    [Theory]
    [InlineData("cached-list")]
    [InlineData("cached-detail")]
    [InlineData("wrong-id")]
    [InlineData("mixed")]
    [InlineData("empty")]
    [InlineData("off")]
    [InlineData("missing-status")]
    public async Task InconclusiveOrDisabledNeverBlocks(string condition)
    {
        var listing = Entry(false, Host("a", true, "offline"));
        var detail = listing.DeepClone().AsObject();
        if (condition == "mixed") detail["providers"]!.AsArray().Add(JsonSerializer.SerializeToNode(Host("b", true, "degraded")));
        if (condition == "empty") detail["providers"] = new JsonArray();
        if (condition == "wrong-id") detail["id"] = "sibling";
        if (condition == "missing-status") detail["providers"]![0]!.AsObject().Remove("status");
        Gateway.Stale = condition == "cached-list";
        Setup(listing, detail, condition == "cached-detail");
        var settings = Config.With("sync.auto_disable_missing_models", condition != "off");
        settings.Save();
        var result = Assert.Single(await new Manager(settings, Api).Sync(false, null, default));
        Assert.True(result.Success, result.Result);
        Assert.False(Gateway.Get("a").Blocked);
    }
}
