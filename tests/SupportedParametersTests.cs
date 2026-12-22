using System.Text.Json;
using System.Text.Json.Nodes;

namespace Litectl.Tests;

public class SupportedParametersTests : ManagerTests
{
    private const string Field = SupportedParameters.Field;

    [Fact]
    public async Task SyncReplacesStaleParametersWithoutRepeatedWrites()
    {
        Gateway.Add("a");
        Gateway.Info("a")[Field] = new JsonArray("cache_control", "tools");
        Gateway.Models[0]!["supported_parameters"] = new JsonArray("temperature", "structured_outputs", "tools", "unknown_flag");
        var preview = Assert.Single(await Manager.Sync(true, null, default));
        Assert.True(preview.Success);
        Assert.Empty(Gateway.Writes);
        Assert.True(Assert.Single(await Manager.Sync(false, null, default)).Success);
        string[] expected = ["response_format", "tools"];
        Assert.Equal(expected, Metadata.Strings(Gateway.Get("a").Info.GetProperty(Field)));
        Gateway.Info("a")[Field] = JsonSerializer.SerializeToNode(expected.Reverse());
        Gateway.Calls.Clear();
        Assert.True(Assert.Single(await Manager.Sync(false, null, default)).Success);
        Assert.Empty(Gateway.Writes);
    }

    [Fact]
    public void MandatoryThinkingSuppressesEvenInferredTemperature()
    {
        Gateway.Add("a");
        Gateway.Info("a")[Field] = new JsonArray("temperature", "custom_flag");
        Gateway.Models[0]!["reasoning"]!["mandatory"] = true;
        Gateway.Models[0]!["supported_parameters"] = new JsonArray("temperature", "tools");
        var model = Catalog.Normalize(ProviderFiles.BuiltIns()["openrouter"].Definition,
            JsonSerializer.SerializeToElement(new { data = Gateway.Models })).Models[0];
        Assert.Equal(["tools"], Assert.IsType<string[]>(model.ModelInfo[Field]));
        Assert.Equal(["tools"], Metadata.Strings(Changes.Build(Gateway.Get("a"), null, model, true).Desired[Field]));
    }

    [Fact]
    public void PartialEvidenceDoesNotInventSamplingOrEffortControls()
    {
        Dictionary<string, object> fields = new() { [Field] = new[] { "streaming", "structured_output", "reasoning", "vision" } };
        SupportedParameters.Normalize(fields);
        Assert.Equal(["reasoning", "response_format", "stream"], Assert.IsType<string[]>(fields[Field]));
        fields = new() { ["supports_function_calling"] = true, ["reasoning_effort_levels"] = new[] { "high" } };
        SupportedParameters.Normalize(fields);
        Assert.Equal(["reasoning_effort", "tools"], Assert.IsType<string[]>(fields[Field]));
        fields = new() { ["supports_vision"] = true };
        SupportedParameters.Normalize(fields);
        Assert.False(fields.ContainsKey(Field));
    }

    [Fact]
    public async Task OptInTracksWithdrawalsAndWritesAnExplicitEmptyList()
    {
        Assert.False(Config.ExposeTemperature);
        var enabled = Config.With("sync.expose_temperature", true);
        enabled.Save();
        var manager = new Manager(Settings.Load(enabled.FilePath), Api);
        Gateway.Models[0]!["supported_parameters"] = new JsonArray("temperature", "top_p");
        var plan = Assert.Single(await manager.Preview([new(ActionKind.Add, FakeGateway.Route, "openrouter")], default)).Plan!;
        Assert.True(Assert.Single(await manager.Commit([plan], default)).Success);
        string[] Current() => Metadata.Strings(Gateway.Get(plan.Id).Info.GetProperty(Field));
        Assert.Equal(["temperature", "top_p"], Current());
        Gateway.Models[0]!["supported_parameters"] = new JsonArray("top_p");
        Assert.True(Assert.Single(await manager.Sync(false, null, default)).Success);
        Assert.Equal(["top_p"], Current());
        Gateway.Models[0]!.AsObject().Remove("supported_parameters");
        Assert.True(Assert.Single(await manager.Sync(false, null, default)).Success);
        Assert.Empty(Current());
        Gateway.Calls.Clear();
        Assert.True(Assert.Single(await manager.Sync(false, null, default)).Success);
        Assert.Empty(Gateway.Writes);
    }

    [Fact]
    public async Task InvalidCatalogEvidencePreservesTheLastList()
    {
        Gateway.Add("a");
        Gateway.Info("a")[Field] = new JsonArray("tools", "seed");
        Gateway.Models[0]!["supported_parameters"] = new JsonArray("tools", false);
        Assert.True(Assert.Single(await Manager.Sync(false, null, default)).Success);
        Assert.Equal(["tools", "seed"], Metadata.Strings(Gateway.Get("a").Info.GetProperty(Field)));
        Gateway.DenyCatalog = true;
        Assert.False(Assert.Single(await Manager.Sync(false, null, default)).Success);
        Assert.Equal(["tools", "seed"], Metadata.Strings(Gateway.Get("a").Info.GetProperty(Field)));
    }

    [Fact]
    public async Task DefaultAlsoAppliesWhenRegistering()
    {
        Gateway.Models[0]!["supported_parameters"] = new JsonArray("temperature");
        var plan = Assert.Single(await Manager.Preview([new(ActionKind.Add, FakeGateway.Route, "openrouter")], default)).Plan!;
        Assert.Empty(Metadata.Strings(plan.Changes.Desired[Field]));
        Assert.True(Assert.Single(await Manager.Commit([plan], default)).Success);
        Assert.Empty(Metadata.Strings(Gateway.Get(plan.Id).Info.GetProperty(Field)));
    }
}
