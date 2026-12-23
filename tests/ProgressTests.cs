using Litectl.ConsoleUI;
using XenoAtom.Ansi;

namespace Litectl.Tests;

public class ProgressTests : ManagerTests
{
    [Fact]
    public void DelayAnimationAndCancellationLeaveUnderlyingPageIntact()
    {
        var page = Enumerable.Repeat("Original", 24).ToArray();
        string[] Draw(long ms, bool cancel = false) =>
            Frame.Activity(page, 80, "blue", ms, "Checking releases", ms, null, cancel, false);
        Assert.Same(page, Draw(249));
        Assert.Contains("Checking releases", string.Join('\n', Draw(250)));
        Assert.NotEqual(Draw(300), Draw(400));
        Assert.DoesNotContain("Elapsed", string.Join('\n', Draw(999)));
        Assert.Contains("Elapsed 1s", string.Join('\n', Draw(1000)));
        var cancelled = string.Join('\n', Draw(10, true));
        Assert.Contains("Cancelling", cancelled);
        Assert.DoesNotContain("[Esc]", cancelled);
        var background = (string[])page.Clone();
        background[^2] = "  Refreshing 3 sources";
        var refresh = Frame.Activity(background, 80, "blue", 100, null, 0, null, false, true);
        Assert.Contains("Refreshing 3 sources", refresh[^2]);
        Assert.Equal(page[^1], refresh[^1]);
        Assert.NotEqual(refresh[^2], Frame.Activity(background, 80, "blue", 200, null, 0, null, false, true)[^2]);
        background[^2] = "  Review pending actions";
        Assert.Contains("Review pending actions", Frame.Activity(background, 80, "blue", 200, null, 0, null, false, true)[^2]);
        Assert.All(page, line => Assert.Equal("Original", line));
        Assert.Same(page, Frame.Activity(page, 80, "blue", 300, null, 0, null, false, false));
    }

    [Theory]
    [InlineData(36, 10)]
    [InlineData(80, 24)]
    public void DialogFitsAndSanitizesModelText(int width, int height)
    {
        var page = Enumerable.Repeat("", height).ToArray();
        var detail = new WorkProgress("Checking", "lab/模型\x1b[2J" + new string('x', 90), 16, 26);
        var frame = Frame.Activity(page, width, "cyan", 1200, "Syncing models", 1200, detail, false, false);
        var text = string.Join('\n', frame);
        Assert.Contains("16/26  62%", text);
        Assert.Contains("[Esc] Cancel", text);
        Assert.DoesNotContain("\x1b[2J", text, StringComparison.Ordinal);
        Assert.All(frame, line => Assert.True(AnsiText.GetVisibleWidth(line, 4) < width));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SyncReportsActualStageAndFinishedCount(bool preview)
    {
        Gateway.Add("a", "First");
        Gateway.Add("b", "Second", FakeGateway.Unrelated);
        List<WorkProgress> events = [];
        var manager = new Manager(Config, Api, events.Add);
        var results = await manager.Sync(preview, null, default);
        Assert.All(results, r => Assert.True(r.Success, r.Result));
        Assert.Equal("Reading LiteLLM inventory", events.First().Stage);
        Assert.Contains(events, e => e.Detail == "OpenRouter · provider 1 of 1");
        var measured = events.Where(e => e.Total > 0).ToArray();
        Assert.Equal([0, 1, 0, 1], measured.Select(e => e.Completed));
        Assert.Equal(["First", "Second", "First", "Second"], measured.Select(e => e.Detail));
        Assert.All(measured, e => Assert.Equal(2, e.Total));
        Assert.Equal(preview ? "Preparing changes" : "Applying and verifying changes", measured.Last().Stage);
        if (preview) Assert.Empty(Gateway.Writes);
    }

    [Fact]
    public async Task BulkPathsCountOnlyTheApprovedRows()
    {
        await Act(new(ActionKind.Add, FakeGateway.Route, "openrouter"));
        await Act(new(ActionKind.Add, FakeGateway.Unrelated, "openrouter"));
        List<WorkProgress> events = [];
        var manager = new Manager(Config, Api, events.Add);
        var plans = (await manager.PreviewPaths(false, default)).Eligible;
        Assert.Equal(2, plans.Length);
        Assert.Equal([0, 1], events.Where(e => e.Stage == "Checking model paths").Select(e => e.Completed));
        events.Clear();
        var results = await manager.CommitPaths(false, plans, default);
        Assert.All(results, r => Assert.True(r.Success, r.Result));
        var measured = events.Where(e => e.Stage == "Updating model paths").ToArray();
        Assert.Equal([0, 1], measured.Select(e => e.Completed));
        Assert.Equal(plans.Select(p => p.Alias), measured.Select(e => e.Detail));
    }
}
