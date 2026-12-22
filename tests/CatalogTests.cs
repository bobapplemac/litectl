using System.Text.Json;

namespace Litectl.Tests;

public abstract class Temporary : IDisposable
{
    protected readonly string Folder = Directory.CreateTempSubdirectory("litectl-test-").FullName;
    private protected virtual Settings Config => Settings.Defaults(Path.Combine(Folder, "settings.toml")).With("litellm.management_key", "synthetic-management");
    public void Dispose() { Directory.Delete(Folder, recursive: true); GC.SuppressFinalize(this); }
}

public class CatalogTests : Temporary
{
    private static JsonElement Read(string name) => JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", name + ".json")));
    private static ProviderDefinition Definition(string id) => ProviderFiles.BuiltIns()[id].Definition;
    private static Resolver Resolver => new(Registry.Parse(Read("registry")));
    private static CatalogSnapshot Snapshot(string provider) => Catalog.Normalize(Definition(provider), Read(provider + "-models"));

    [Fact]
    public void CheckmarkRequiresAnAddedRouteWithinTheVisibleGroup()
    {
        var router = Definition("openrouter");
        var offers = Resolver.List(router, Snapshot("openrouter")).ToArray();
        var original = offers.Single(o => o.Route == FakeGateway.Route);
        var floor = offers.Single(o => o.Route == FakeGateway.Route + ":floor");
        var other = original with { Provider = Definition("aimlapi") };
        var gateway = new FakeGateway();
        var row = gateway.Add("a", route: floor.Route);
        Binding[] inventory = [new(row, router, SyncStatus.Excluded, "")];
        Assert.Equal("✓ ", ConsoleUI.Tui.CatalogMarker([other, original, floor], inventory));
        Assert.Equal("  ", ConsoleUI.Tui.CatalogMarker([original, other], inventory));
        Assert.Equal("  ", ConsoleUI.Tui.CatalogMarker([floor with { Provider = other.Provider }], inventory));
        Assert.Equal("  ", ConsoleUI.Tui.CatalogMarker([floor], []));
    }

    [Theory]
    [InlineData("openrouter", 4)]
    [InlineData("openference", 9)]
    [InlineData("openuncensored", 2)]
    [InlineData("aimlapi", 4)]
    public void RealFixturesNormalize(string provider, int count)
    {
        var catalog = Snapshot(provider);
        Assert.Equal(count, catalog.Models.Count);
        Assert.All(catalog.Models, model => Assert.DoesNotContain(model.Warnings,s => s.Contains("Invalid")));
    }

    [Theory]
    [InlineData(74)]
    [InlineData(104)]
    public void ProviderCatalogUsesListedRatesWithoutChangingSyncPricing(int width)
    {
        var provider = Definition("openuncensored");
        var listing = JsonSerializer.SerializeToElement(new { data = new[] { new
        {
            id = "deepseek-v4.1-flash-1017-uncensored", context_length = 1000000,
            pricing = new { prompt = "0.00000033", completion = "0.00000132" }
        } } });
        var model = Assert.Single(Catalog.Normalize(provider, listing).Models);
        Assert.Empty(model.Pricing);
        Assert.True(model.ConditionalPricing);
        var offer = Resolver.Resolve(provider, model);
        var row = ConsoleUI.Tui.ProviderRow(offer, width);
        Assert.Contains("(Uncensored)", row);
        Assert.Contains("1,000,000", row);
        Assert.Contains("$0.33*", row);
        Assert.EndsWith("$1.32*", row);
        Assert.True(row.Length <= width);
        Assert.Equal(width == 104, row.Contains("deepseek"));
        Assert.DoesNotContain("$", ConsoleUI.Tui.ProviderRow(offer with { Model = model with { Expiry = "2000-01-01" } }, width));
    }

    [Fact]
    public void ProviderRowsKeepFreeEstimatesAndUnknownPricesDistinct()
    {
        var original = Resolver.List(Definition("openrouter"), Snapshot("openrouter")).First();
        var model = original.Model with
        {
            ConditionalPricing = false, Warnings = [EndpointPrices.Estimate],
            Pricing = new Dictionary<string, object> { ["input_cost_per_token"] = 0m, ["output_cost_per_token"] = 0.000002m }
        };
        var offer = original with { Model = model };
        var row = ConsoleUI.Tui.ProviderRow(offer, 74);
        Assert.Contains("Free", row);
        Assert.EndsWith("~$2", row);
        var synthetic = ConsoleUI.Tui.ProviderRow(offer with { Synthetic = true }, 74);
        Assert.Equal(3, synthetic.Count(c => c == '—'));
        Assert.DoesNotContain("Free", synthetic);
    }

    [Fact]
    public void ComposeVariantsPreservesProviderEvidence()
    {
        var offers = Resolver.List(Definition("openference"), Snapshot("openference")).ToArray();
        var qwen = offers.Single(x => x.Route == "Qwen4-35B-A3B-Uncensored-Free");
        Assert.Equal("openference/alibaba/qwen4-35b-a3b-uncensored-free", qwen.Alias);
        Assert.Equal("Qwen4 35B-A3B (Uncensored, Free)", qwen.Name.Title);
        Assert.Equal(0m, qwen.Model.Pricing["input_cost_per_token"]);
        Assert.Equal(["none","max","high","low"], Assert.IsType<string[]>(qwen.Model.ModelInfo["reasoning_effort_levels"]));
        var paid = offers.Single(x => x.Route == "DeepSeek-V4.1-Flash-1017");
        Assert.Contains("off_peak_pricing", paid.Model.ModelInfo);
        Assert.Equal("deepseek/deepseek-v4.1-flash-1017", paid.Name.Id);
        Assert.False((bool)offers.Single(x => x.Route == "DeepSeek-V4-Pro-0813").Model.ModelInfo["supports_vision"]);
        Assert.DoesNotContain(offers, x => x.Route.Contains("Image"));
    }

    [Fact]
    public void ExactAndSelectableRoutesKeepDistinctIdentities()
    {
        var offers = Resolver.List(Definition("openrouter"), Snapshot("openrouter")).ToArray();
        const string id = "deepseek/deepseek-v4.1-flash-1017";
        var floor = offers.Single(x => x.Route == id + ":floor");
        Assert.True(floor.Synthetic);
        Assert.Equal("openrouter/" + id + ":floor", floor.Alias);
        Assert.Equal("DeepSeek V4.1 Flash 1017 (Floor)", floor.Name.Title);
        Assert.Equal(id + ":tee", offers.Single(x => x.Route == id + ":tee").Name.Id);
        Assert.DoesNotContain(offers, x => x.Route.Contains(":tee:") || x.Route.Contains("batch"));
        var item = Resolver.List(Definition("openuncensored"), Snapshot("openuncensored")).First();
        Assert.Equal(id + "-uncensored-thinking", item.Name.Id);
        Assert.True(item.Model.ConditionalPricing);
    }

    [Fact]
    public void ProviderAndGlobalCatalogsSeparateDerivativesAndKeepServiceOptionsTogether()
    {
        const string id = "deepseek/deepseek-v4.1-flash-1017";
        var row = Snapshot("aimlapi").Models.First() with { Weights = null, BaseModel = null };
        var state = State.Empty(Config);
        Offering Offer(string provider, string route) =>
            state.Apply(Resolver.Resolve(Definition(provider), row with { Id = route }));

        var original = Offer("aimlapi", id);
        var uncensored = Offer("aimlapi", "aimlapi/deepseek-v4.1-flash-1017-uncensored");
        var free = Offer("openference", "DeepSeek-V4.1-Flash-1017-Uncensored-Free");
        var thinking = Offer("openuncensored", "deepseek-v4.1-flash-1017-uncensored-thinking");
        var all = new[] { original, uncensored, free, thinking };
        Assert.Equal(2, all.Where(x => x.Provider.Id == "aimlapi").DistinctBy(x => x.Group).Count());
        Assert.Equal(3, all.DistinctBy(x => x.Group).Count());
        Assert.Equal(id + "-uncensored", uncensored.Group);
        Assert.Equal(uncensored.Group, free.Group);
        Assert.Equal("DeepSeek V4.1 Flash 1017 (Uncensored)", free.CatalogTitle);
        Assert.Equal(uncensored.CatalogTitle, free.CatalogTitle);
        Assert.EndsWith("(Uncensored, Free)", free.Name.Title);
        Assert.EndsWith("(Uncensored, Thinking)", ConsoleUI.Frame.CatalogCell(thinking.CatalogTitle, 40));
        Assert.Equal(original.Group, Offer("aimlapi", id + "-tee").Group);
        var router = Resolver.List(Definition("openrouter"), Snapshot("openrouter"));
        foreach (var suffix in new[] { ":floor", ":nitro", ":tee" })
        {
            var option = router.Single(o => o.Route == id + suffix);
            Assert.Equal(original.Group, option.Group);
            Assert.Equal(original.CatalogTitle, option.CatalogTitle);
        }
    }

    [Fact]
    public void ContradictionRequiresReview()
    {
        var provider = Definition("openuncensored");
        var row = Snapshot("openuncensored").Models[0] with
        {
            Id = "deepseek-v4.1-flash-0910-uncensored", BaseModel = "deepseek-ai/DeepSeek-V4.1-Flash-1017"
        };
        var result = Resolver.Resolve(provider, row);
        Assert.True(result.ConfirmIdentity);
        Assert.Contains("Conflicting", result.Evidence);
        Assert.Contains("0910", result.Name.Id);
    }

    [Fact]
    public void PreserveLineageAndDetectCompetingAliases()
    {
        var candidate = Snapshot("openuncensored").Models.First() with
        {
            Id = "abliterated-large-flash", BaseModel = "deepseek-ai/DeepSeek-V4.1-Flash-1017"
        };
        var offer = Resolver.Resolve(Definition("openuncensored"), candidate);
        Assert.True(offer.ConfirmIdentity);
        Assert.EndsWith("/abliterated-large-flash", offer.Alias);
        var model = Snapshot("aimlapi").Models.First() with
        {
            Id = "google/gemini-3-8-flash", Weights = null, BaseModel = null
        };
        var a = Resolver.Resolve(Definition("aimlapi"), model);
        var b = Resolver.Resolve(Definition("aimlapi"), model with { Id = "google/gemini-3.8-flash" });
        Assert.NotEqual(a.Route, b.Route);
        Assert.Equal(a.Alias, b.Alias);
        Assert.True(a.ConfirmIdentity);
        Assert.True(Resolver.Resolve(Definition("aimlapi"), model with { Id = "deepseek/deepseek-chat" }).Dynamic);
    }

    [Fact]
    public void CronMatchesOnlyItsOwnEntry()
    {
        var enabled = Config.With("schedule.enabled", true);
        string binary = Path.Combine(Folder, "it's my app");
        const string other = "10 5 * * * echo hello\n";
        var jobs = Cron.Edit(other, enabled, binary);
        Assert.StartsWith(other, jobs);
        Assert.Equal(jobs, Cron.Edit(jobs, enabled, binary));
        Assert.Equal("Installed", Cron.Status(enabled, binary, jobs + other));
        Assert.Equal(other, Cron.Edit(jobs, Config, binary));
        Assert.Equal(jobs, Cron.Edit(jobs, Config, binary + "x"));
        Assert.False(Cron.Valid("0 1/2 * * 0;id"));
    }

    [Fact]
    public void SchemaIsDeterministic()
    {
        var json = ProviderSchema.Generate();
        Assert.Equal(json, ProviderSchema.Generate());
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(1, doc.RootElement.GetProperty("properties").GetProperty("schemaVersion").GetProperty("const").GetInt32());
    }

    [Fact]
    public void ExternalDefinitionReplacesAndNeverFallsBackOnInvalidOverride()
    {
        var manifest = ProviderFiles.BuiltIns()["openference"].Unresolved;
        File.WriteAllText(Path.Combine(Folder,"external.jsonc"), "// offline\n" + manifest.Replace("openference","example"));
        Assert.Equal(5, ProviderFiles.Load(Folder).Providers.Count);
        File.WriteAllText(Path.Combine(Folder,"one.json"),manifest.Replace("\"schemaVersion\": 1","\"schemaVersion\": 42"));
        Assert.False(ProviderFiles.Load(Folder).Providers.ContainsKey("openference"));
        File.WriteAllText(Path.Combine(Folder,"two.json"),manifest);
        Assert.False(ProviderFiles.Load(Folder).Providers.ContainsKey("openference"));
        File.WriteAllText(Path.Combine(Folder,"bad.json"),"{");
        Assert.True(ProviderFiles.Load(Folder).Unidentified);
        Assert.Empty(ProviderFiles.Load(Folder).Providers);
    }

    [Fact]
    public void FieldsAreIndependentAndUnknownIsDistinct()
    {
        var doc = JsonSerializer.SerializeToElement(new { list = Array.Empty<string>(), price = 0, limit = -1 });
        Assert.Null(Metadata.Evaluate("supports_vision", new("$.list", Contains: "image"),doc));
        Assert.Equal(false, Metadata.Evaluate("supports_vision", new("$.list", Contains: "image", Exhaustive:true),doc));
        Assert.Equal(true,Metadata.Evaluate("supports_prompt_caching", new("$.price", Exists:true),doc));
        Assert.Empty(Assert.IsType<string[]>(Metadata.Evaluate("reasoning_effort_levels", new("$.list"),doc)));
        Assert.Throws<FormatException>(() => Metadata.Evaluate("max_tokens",new("$.limit"),doc));
    }

    [Fact]
    public void SettingsRoundTripPrivateAndUnresolved()
    {
        if (!OperatingSystem.IsLinux()) return;
        var settings = Config.With("litellm.management_key","${KEY}");
        settings.Save();
        Assert.Equal(Disk.Private, File.GetUnixFileMode(settings.FilePath));
        var loaded = Settings.Load(settings.FilePath);
        Assert.Equal("key-value",loaded.ManagementKey(_ => "key-value"));
        loaded.With("logging.file_enabled", true).Save();
        Assert.Contains("${KEY}", File.ReadAllText(settings.FilePath));
        Config.Save();
        File.SetUnixFileMode(settings.FilePath, Disk.Private | UnixFileMode.OtherRead);
        Assert.Throws<ConfigurationError>(() => Settings.Load(settings.FilePath));
        Assert.Throws<ConfigurationError>(() => Config.With("sync.missing_model_confirmations",0));
        Assert.Throws<ConfigurationError>(() => Config.With("schedule.cron","@daily command"));
    }
}
