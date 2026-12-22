using System.Text.Json;
using System.Text.Json.Nodes;

namespace Litectl.Tests;

public class AimlSchemaTests : ManagerTests
{
    private static readonly ProviderDefinition Provider = ProviderFiles.BuiltIns()["aimlapi"].Definition;
    private const string Id = "lab/model+1";
    private static CatalogModel Model => Catalog.Normalize(Provider, JsonSerializer.SerializeToElement(new
    {
        data = new[] { new { id = Id, modalities = new { output = new[] { "text" } },
            capabilities = new[] { "streaming", "tools" }, info = new { contextLength = 8192 } } }
    })).Models.Single();

    private static JsonObject Branch(string id, params string[] efforts)
    {
        var fields = JsonSerializer.SerializeToNode(new
        {
            model = new { @enum = new[] { id } }, messages = new { }, temperature = new { },
            tool_choice = new { }, provider = new { }, max_tokens = new { }
        })!.AsObject();
        if (efforts.Length > 0)
            fields["reasoning_effort"] = JsonSerializer.SerializeToNode(new { type = "string", @enum = efforts });
        return new JsonObject { ["properties"] = fields };
    }

    private static JsonElement Document(object schema) => JsonSerializer.SerializeToElement(new
    {
        paths = new Dictionary<string, object> { ["/v1/chat/completions"] = new { post = new {
            requestBody = new { content = new Dictionary<string, object> { ["application/json"] = new { schema } } }
        } } }
    });

    [Fact]
    public async Task ExactAlternativesSupplyEffortsAndOnlySharedParameters()
    {
        var first = Branch(Id, "none", "low", "high");
        first["properties"]!["seed"] = new JsonObject();
        var doc = Document(new { anyOf = new[] { first, Branch(Id, "none", "high", "max") } });
        Gateway.Instead = request =>
        {
            Assert.Equal("https://api.aimlapi.com/docs-json?model=lab%2Fmodel%2B1&endpoint=openai%2Fchat-completions",
                request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            return FakeGateway.Json(doc);
        };
        var model = await Api.Details(Provider, Model, default);
        var fields = Changes.Build(null, null, model).Desired;
        Assert.Equal(["none", "low", "high", "max"], Metadata.Strings(fields["reasoning_effort_levels"]));
        Assert.Equal(["max_tokens", "reasoning_effort", "stream", "tool_choice", "tools"],
            Metadata.Strings(fields[SupportedParameters.Field]));
        Assert.True(fields["supports_reasoning"].GetBoolean());
        Assert.Contains("temperature", Metadata.Strings(Changes.Build(null, null, model, true).Desired[SupportedParameters.Field]));
    }

    [Fact]
    public void NoSelectorClearsStaleLevels()
    {
        var fields = Changes.Build(null, null, AimlSchema.Read(Model, Document(Branch(Id)))).Desired;
        Assert.Empty(Metadata.Strings(fields["reasoning_effort_levels"]));
        Assert.DoesNotContain("reasoning_effort", Metadata.Strings(fields[SupportedParameters.Field]));
    }

    [Theory]
    [InlineData("other", "low")]
    [InlineData(Id, "unrecognized")]
    [InlineData(Id, "denied")]
    [InlineData(Id, "malformed")]
    public async Task UnverifiedSchemaPreservesExistingLevelsAndParameters(string id, string value)
    {
        Gateway.Instead = _ => value switch
        {
            "denied" => new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden),
            "malformed" => FakeGateway.Json(Document(new { anyOf = Array.Empty<object>() })),
            _ => FakeGateway.Json(Document(Branch(id, value)))
        };
        var model = await Api.Details(Provider, Model, default);
        var fields = Changes.Build(null, null, model).Desired;
        Assert.False(fields.ContainsKey("reasoning_effort_levels"));
        Assert.False(fields.ContainsKey(SupportedParameters.Field));
        Assert.Equal(8192, fields["max_input_tokens"].GetInt32());
    }
}
