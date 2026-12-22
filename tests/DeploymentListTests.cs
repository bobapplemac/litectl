using Litectl.ConsoleUI;
using XenoAtom.Ansi;
using XenoAtom.Terminal;

namespace Litectl.Tests;

public class DeploymentListTests
{
    private readonly FakeGateway gateway = new();

    private Binding Row(string id, string path, string? title, SyncStatus status = SyncStatus.Included, bool blocked = false)
    {
        gateway.Add(id, path);
        gateway.Info(id)["display_name"] = title;
        gateway.Info(id)["blocked"] = blocked;
        return new(gateway.Get(id), null, status, "");
    }

    private static Navigation List(Binding[] rows, Action<string>? inspect = null)
    {
        var nav = new Navigation(new Page(() => new("Deployments", [])));
        var list = new DeploymentList("All visible", () => rows, inspect ?? (_ => { }));
        nav.Push(list.Content, results: true);
        return nav;
    }

    private static string[] Draw(Navigation nav, int columns = 130, int lines = 24) =>
        Frame.Render(nav, columns, lines, "cyan");

    [Fact]
    public void WideColumnsShowLiveValuesAndOnlyExceptions()
    {
        var nav = List([
            Row("a", "alpha/lab/path", "模型 · Alpha"),
            Row("b", "bravo/lab/path", "Bravo", SyncStatus.Excluded, true),
            Row("c", "charlie/lab/path", null, SyncStatus.Review)
        ]);
        var frame = Draw(nav);
        Assert.Contains(frame, l => l.Contains("3 models · 1 included in sync"));
        Assert.Contains(frame, l => l.Contains("Display name") && l.Contains("Model path"));
        Assert.DoesNotContain(frame, l => l.Contains("Included"));
        var a = Assert.Single(frame, l => l.Contains("模型 · Alpha") && l.Contains("alpha/lab/path"));
        var b = Assert.Single(frame, l => l.Contains("bravo/lab/path") && l.Contains("Disabled · Excluded"));
        Assert.Contains(frame, l => l.Contains("(no display name)") && l.Contains("Review"));
        Assert.Equal(AnsiText.GetVisibleWidth(a.AsSpan()[..a.IndexOf("alpha/", StringComparison.Ordinal)], 4),
            AnsiText.GetVisibleWidth(b.AsSpan()[..b.IndexOf("bravo/", StringComparison.Ordinal)], 4));
    }

    [Fact]
    public void F2CyclesAndPreservesQueryAndExactTarget()
    {
        string? opened = null;
        var nav = List([
            Row("a", "a/lab/path", "Zed"),
            Row("b", "b/lab/path", "Alpha"),
            Row("c", "c/lab/path", "Echo", SyncStatus.Excluded)
        ], id => opened = id);
        string Order() => string.Concat(nav.Page.Filter(nav.Page.Content()).Select(c => c.Id));
        nav.Handle(Key.TextKey("lab"));
        Assert.Equal("bca", Order());
        nav.Handle(new(TerminalKey.F2));
        Assert.Equal("abc", Order());
        nav.Handle(new(TerminalKey.F2));
        Assert.Equal("cba", Order());
        Assert.Equal("lab", nav.Page.Query);
        nav.Handle(new(TerminalKey.Enter));
        Assert.Equal("b", opened);
        nav.Handle(new(TerminalKey.F2));
        Assert.Equal("bca", Order());
        nav.Page.Search("zed");
        Assert.Equal("a", Order());
        nav.Page.Search("excluded");
        Assert.Equal("c", Order());
    }

    [Fact]
    public void StackedRowsPageAndResizeWithoutSplittingTheSelection()
    {
        var nav = List(Enumerable.Range(0, 22).Select(i => Row($"{i}", $"provider/name-{i:00}", $"Title {i:00}")).ToArray());
        Draw(nav, 80);
        int pageSize = nav.Visible;
        nav.Handle(new(TerminalKey.PageDown));
        var narrow = Draw(nav, 80);
        var line = Array.FindIndex(narrow, l => l.Contains($"> Title {pageSize:00}"));
        Assert.True(line > 0);
        Assert.Contains($"provider/name-{pageSize:00}", narrow[line + 1]);
        var wide = Draw(nav);
        Assert.Contains(wide, l => l.Contains($"> Title {pageSize:00}") && l.Contains($"provider/name-{pageSize:00}"));
        nav.Handle(new(TerminalKey.End));
        Assert.Contains(Draw(nav, 80), l => l.Contains("provider/name-21"));
    }

    [Fact]
    public void FocusedLongPathExpandsInAWideTable()
    {
        var path = "provider/lab/" + new string('x', 70) + "-thinking";
        var nav = List([Row("a", "a/lab/name", "A"), Row("b", path, new string('y', 45) + " · Provider")]);
        Draw(nav, 128);
        nav.Handle(new(TerminalKey.Down));
        var frame = Draw(nav, 128);
        int selected = Array.FindIndex(frame, line => line.Contains(" · Provider"));
        Assert.True(selected > 0);
        Assert.Contains(path, frame[selected + 1]);
        Assert.Contains(frame, line => line.Contains("a/lab/name"));
    }

    [Theory]
    [InlineData(36, 10)]
    [InlineData(45, 15)]
    [InlineData(80, 24)]
    [InlineData(105, 30)]
    [InlineData(170, 40)]
    public void LongValuesStayInsideTerminalAndNeverInjectMarkup(int columns, int lines)
    {
        var nav = List([Row("long", new string('a', 200), "test\u001b[2J" + new string('界', 80), SyncStatus.Unsupported, true)]);
        var frame = Draw(nav, columns, lines);
        Assert.All(frame, line =>
        {
            Assert.DoesNotContain("\u001b[2J", line, StringComparison.Ordinal);
            Assert.True(AnsiText.GetVisibleWidth(line, 4) <= columns, line);
        });
        Assert.Contains(frame, l => l.Contains("Disabled"));
    }
}
