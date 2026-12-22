using System.Text.Json;
using System.Text.Json.Nodes;

namespace Litectl.Tests;

public class SupportedParametersTests : ManagerTests
{
    private const string Field = SupportedParameters.Field;

    [Fact]
    public async Task SyncMergesWithoutTouchingOtherParametersOrRepeatingWrites()
    {
        Gateway.Add("a");
        Gateway.Info("a")[Field] = new JsonArray("cache_control", "tools");
        Gateway.Models[0]!["supported_parameters"] = new JsonArray("temperature", "structured_outputs", "tools", "unknown_flag");
        var preview = Assert.Single(await Manager.Sync(true, null, default));
        Assert.True(preview.Success);
        Assert.Empty(Gateway.Writes);
        Assert.True(Assert.Single(await Manager.Sync(false, null, default)).Success);
        string[] expected = ["cache_control", "tools", "response_format", "temperature"];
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
        Assert.Equal(["custom_flag", "tools"], Metadata.Strings(Changes.Build(Gateway.Get("a"), null, model).Desired[Field]));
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
    public void ExplicitNegativeRemovesOnlyTheNamedParameter()
    {
        Gateway.Add("a");
        Gateway.Info("a")[Field] = new JsonArray("tools", "seed", "temperature");
        Dictionary<string, JsonElement> desired = new() { ["supports_function_calling"] = JsonSerializer.SerializeToElement(false) };
        SupportedParameters.Merge(Gateway.Get("a"), desired, []);
        Assert.Equal(["seed", "temperature"], Metadata.Strings(desired[Field]));
    }

    [Fact]
    public void InvalidExistingListIsNotOverwritten()
    {
        Gateway.Add("a");
        Gateway.Info("a")[Field] = new JsonArray("tools", false);
        Dictionary<string, JsonElement> desired = new() { [Field] = JsonSerializer.SerializeToElement(new[] { "temperature" }) };
        List<string> notes = [];
        SupportedParameters.Merge(Gateway.Get("a"), desired, notes);
        Assert.Empty(desired);
        Assert.Single(notes);
    }
}
