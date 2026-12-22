namespace Litectl.Tests;

public class DisplayTitleTests : ManagerTests
{
    private const string Title = "DeepSeek V4.1 Flash 1017";
    private const string Label = Title + " · OpenRouter";

    [Fact]
    public async Task DefaultLabelsOnlyTheClientFacingName()
    {
        Assert.Equal("always", Config.ProviderSuffix);
        Assert.Throws<ConfigurationError>(() => Config.With("sync.provider_suffix", "sometimes"));
        var plan = await Preview(new Intent(ActionKind.Add, FakeGateway.Route, "openrouter"));
        Assert.Equal(Title, plan.Offer!.Name.Title);
        Assert.Equal(Label, plan.Changes.Desired["display_name"].GetString());
        Assert.Equal("openrouter/" + FakeGateway.Route, plan.Alias);
    }

    [Fact]
    public void DuplicateComparisonIgnoresCaseButPreservesVariants()
    {
        var providers = ProviderFiles.BuiltIns();
        var router = providers["openrouter"].Definition;
        var other = providers["openference"].Definition;
        var titles = new DisplayTitles(Config.With("sync.provider_suffix", "duplicates"), [],
            [("a", "Ergo"), ("b", "ergo"), ("c", "Ergo (Free)")]);
        Assert.Equal("Ergo · OpenRouter", titles.Format("Ergo · OpenRouter", router));
        Assert.Equal("ergo · " + other.DisplayName, titles.Format("ergo", other));
        Assert.Equal("Ergo (Free)", titles.Format("Ergo (Free)", other));
    }

    [Fact]
    public async Task DuplicateChangesConvergeAndExcludedRowsStillCount()
    {
        var config = Config.With("sync.provider_suffix", "duplicates");
        config.Save();
        var manager = new Manager(Settings.Load(config.FilePath), Api);
        string? Name(string id) => Deployment.Text(Gateway.Get(id).Info, "display_name");
        Gateway.Add("a", "One");
        await manager.Sync(false, null, default);
        Assert.Equal(Title, Name("a"));
        Gateway.Add("b", "Two");
        await manager.Sync(false, null, default);
        Assert.Equal(Label, Name("a"));
        Assert.Equal(Label, Name("b"));
        await manager.SetSync(Bind("b"), false, default);
        Gateway.Calls.Clear();
        await manager.Sync(false, null, default);
        Assert.Empty(Gateway.Writes);
        Assert.Equal(Label, Name("a"));
        Gateway.Rows.Remove("b");
        await manager.Sync(false, null, default);
        Assert.Equal(Title, Name("a"));
    }
}
