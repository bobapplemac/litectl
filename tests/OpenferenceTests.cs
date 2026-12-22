using System.Text.Json;

namespace Litectl.Tests;

public class OpenferenceTests
{
    private const string Route = "DeepSeek-V4.1-Flash-1214";
    private static Dictionary<string, JsonElement> Read(string id, object reasoning)
    {
        var entry = new { id, output_modalities = new[] { "text" }, reasoning };
        var model = Catalog.Normalize(ProviderFiles.BuiltIns()["openference"].Definition,
            JsonSerializer.SerializeToElement(new { data = new[] { entry } })).Models.Single();
        return Changes.Build(null, null, model).Desired;
    }

    [Theory]
    [InlineData(Route)]
    [InlineData(Route + "-Free")]
    [InlineData(Route + "-Uncensored")]
    [InlineData("Qwen4-35B-A3B-Uncensored")]
    [InlineData("Qwen4-35B-A3B-Uncensored-Free")]
    public void VerifiedRoutesKeepDynamicEfforts(string id)
    {
        var fields = Read(id, new { supported = true, control = "effort", supported_efforts = new[] { "high", "low" } });
        Assert.Equal(["none", "high", "low"], Metadata.Strings(fields["reasoning_effort_levels"]));
        Assert.Contains("reasoning_effort", Metadata.Strings(fields[SupportedParameters.Field]));
        Assert.False(fields.ContainsKey("default_reasoning_effort"));
    }

    [Theory]
    [InlineData("Qwen3.8-27B")]
    [InlineData(Route + "-Uncensored-Free")]
    [InlineData("deepseek-v4.1-flash-1214")]
    public void NoInheritance(string id)
    {
        var fields = Read(id, new { supported = true, control = "effort", supported_efforts = new[] { "low" } });
        Assert.Equal(["low"], Metadata.Strings(fields["reasoning_effort_levels"]));
    }

    [Fact]
    public void LiveControlsTakePrecedence()
    {
        string[] Levels(object r) => Metadata.Strings(Read(Route, r)["reasoning_effort_levels"]);
        Assert.Equal(["high", "none"], Levels(new { supported = true, control = "effort", supported_efforts = new[] { "high", "none" } }));
        Assert.Empty(Levels(new { supported = true, control = "always_on" }));
        Assert.Empty(Levels(new { supported = false, control = "effort", supported_efforts = new[] { "low" } }));
        Assert.Empty(Levels(new { supported = true, control = "effort", supported_efforts = Array.Empty<string>() }));
        Assert.Equal(["low"], Levels(new { supported = true, control = "effort", supports_disable = false, supported_efforts = new[] { "low" } }));
        Assert.False(Read(Route, new { supported = true, control = "effort" }).ContainsKey("reasoning_effort_levels"));
    }
}
