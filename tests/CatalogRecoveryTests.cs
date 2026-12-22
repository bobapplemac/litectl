using System.Text.Json.Nodes;

namespace Litectl.Tests;

public class CatalogRecoveryTests : ManagerTests
{
    private const string Route = "sample-uncensored";

    private static JsonObject Item(string id)
    {
        var item = FakeGateway.Item(id);
        item["output_modalities"] = new JsonArray("text");
        item["modalities"] = new JsonObject { ["output"] = new JsonArray("text") };
        item["available"] = true;
        item["providers"] = new JsonArray(new JsonObject { ["name"] = "a", ["configured"] = true,
            ["status"] = "online", ["supports_tools"] = true, ["supports_streaming"] = true });
        return item;
    }

    private void Setup(string id)
    {
        var provider = ProviderFiles.BuiltIns()[id].Definition;
        Gateway.Add("a", credential: id);
        Gateway.Credentials.Add(id);
        Gateway.Params("a")["custom_llm_provider"] = provider.LiteLlm.Adapter;
        Gateway.Params("a")["api_base"] = provider.LiteLlm.ApiBase;
        Gateway.Params("a")["model"] = Route;
        Gateway.Models = new JsonArray(Item(Route), Item("other"));
        if (id == "openuncensored")
            Gateway.Instead = request => request.RequestUri!.AbsolutePath == "/v1/models/" + Route
                ? FakeGateway.Json(Item(Route)) : null;
    }

    private async Task Sync()
    {
        var outcome = Assert.Single(await Manager.Sync(false, null, default));
        Assert.True(outcome.Success, outcome.Result);
    }

    [Theory]
    [InlineData("aimlapi")]
    [InlineData("openrouter")]
    [InlineData("openference")]
    [InlineData("openuncensored")]
    public async Task OnlyVerifiedReturnRecoversAndKeepDisabledStopsFurtherRecovery(string id)
    {
        Setup(id);
        await Sync();
        Assert.NotNull(Bind("a").History!.Presence);
        Gateway.Models.RemoveAt(0);
        await Sync();
        Assert.True(Gateway.Get("a").Blocked);
        Assert.NotNull(Bind("a").History!.MissingScope);
        Gateway.Models.Insert(0, Item(Route));
        Gateway.Stale = true;
        await Sync();
        Assert.True(Gateway.Get("a").Blocked);
        Gateway.Stale = false;
        if (id == "openuncensored")
        {
            Gateway.Models[0]!["available"] = false;
            await Sync();
            Assert.True(Gateway.Get("a").Blocked);
            Gateway.Models[0]!["available"] = true;
        }
        await Sync();
        Assert.False(Gateway.Get("a").Blocked);
        Gateway.Models.RemoveAt(0);
        await Sync();
        Assert.True(Gateway.Get("a").Blocked);
        await Manager.KeepDisabled(Bind("a"), default);
        Gateway.Models.Add(Item(Route));
        await Sync();
        Assert.True(Gateway.Get("a").Blocked);
        Assert.Null(Bind("a").History!.MissingScope);
    }

    [Fact]
    public async Task UncountedCatalogRejectsPaginationAndContractionWithoutReplacingBaseline()
    {
        Setup("openference");
        Gateway.Models.Add(Item("third"));
        await Sync();
        Gateway.Models.RemoveAt(0);
        Gateway.Instead = r => r.RequestUri!.AbsolutePath == "/v1/models"
            ? FakeGateway.Json(new { @object = "list", data = Gateway.Models, has_more = true }) : null;
        await Sync();
        Assert.False(Gateway.Get("a").Blocked);
        Gateway.Instead = null;
        Gateway.Models.RemoveAt(0);
        await Sync();
        await Sync();
        Assert.False(Gateway.Get("a").Blocked);
        Gateway.Models.Add(Item("third"));
        Assert.False(Assert.Single(await Manager.Sync(false, null, default)).Success);
        Assert.False(Gateway.Get("a").Blocked);
        Gateway.Models[1] = Item("other");
        await Sync();
        Assert.True(Gateway.Get("a").Blocked);
    }
}
