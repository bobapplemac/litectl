using Litectl.ConsoleUI;
using XenoAtom.Terminal;

namespace Litectl.Tests;

public class NavigationTests
{
    private static Navigation Build()
    {
        var root = new Page(() => new("Testing", []));
        return new Navigation(root, new(() => new("Other", [])));
    }

    [Fact]
    public void RootEscapeAsksOnEveryTabAndQStillQuits()
    {
        var nav = Build();
        for (int tab = 0; tab < 2; tab++)
        {
            nav.Go(tab);
            nav.Handle(new(TerminalKey.Escape));
            Assert.True(nav.QuitPrompt);
            Assert.Contains("Quit litectl?", string.Join('\n', Frame.Render(nav, 80, 24, "blue")));
            nav.Handle(Key.TextKey("2"));
            nav.Handle(new(TerminalKey.Enter));
            Assert.False(nav.QuitPrompt);
            Assert.False(nav.Quit);
            nav.Handle(new(TerminalKey.Escape));
            nav.Handle(new(TerminalKey.Right));
            nav.Handle(new(TerminalKey.Escape));
            Assert.False(nav.Quit);
            Assert.Equal(0, nav.BackSteps);
        }
        nav.Handle(new(TerminalKey.Escape));
        nav.Handle(new(TerminalKey.Down));
        nav.Handle(new(TerminalKey.Enter));
        Assert.True(nav.Quit);
        nav = Build();
        nav.Handle(Key.TextKey("q"));
        Assert.True(nav.Quit);
        nav = Build();
        nav.Push(() => new("Details", []));
        nav.Handle(Key.TextKey("Q"));
        Assert.True(nav.Quit);
    }

    [Fact]
    public void BackStepsIncludeParentQueriesAndEditorAndTrackEachTab()
    {
        var nav = Build();
        nav.Handle(Key.TextKey("/"));
        nav.Handle(Key.TextKey("Q"));
        nav.Push(() => new("Models", []), results: true);
        nav.Handle(Key.TextKey("4"));
        nav.Message("Review");
        nav.Ask("Model name", "lab/model", _ => Assert.Fail());
        Assert.Equal(2, nav.Depth);
        Assert.Equal(5, nav.BackSteps);
        Assert.Contains("Depth 2  Esc x5 to top", Frame.Render(nav, 80, 24, "blue")[0]);
        nav.Handle(new(TerminalKey.Escape));
        nav.Handle(new(TerminalKey.Tab));
        Assert.Equal(0, nav.BackSteps);
        nav.Handle(new(TerminalKey.Tab, Shift: true));
        for (int i = 4; i > 0; i--)
        {
            Assert.Equal(i, nav.BackSteps);
            nav.Handle(new(TerminalKey.Escape));
        }
        Assert.True(nav.AtRoot);
        Assert.False(nav.QuitPrompt);
        Assert.False(nav.Quit);
    }

    [Fact]
    public void EditInPlaceKeepsTheModelAndSuffix()
    {
        var nav = Build();
        string? saved = null;
        nav.Ask("Edit", "old/model-42:floor", value => saved = value);
        nav.Handle(new(TerminalKey.Home));
        nav.Handle(new(TerminalKey.Right));
        nav.Handle(new(TerminalKey.Delete));
        nav.Handle(new(TerminalKey.Backspace));
        nav.Handle(new(TerminalKey.Delete));
        nav.Handle(new(TerminalKey.Unknown, "new", Paste: true));
        Assert.Equal(3, nav.Input!.Cursor);
        Assert.Contains("new\x1b[7m/", Frame.EditLine(nav.Input, 32));
        nav.Handle(new(TerminalKey.End));
        nav.Handle(new(TerminalKey.Left));
        nav.Handle(new(TerminalKey.Delete));
        nav.Handle(Key.TextKey("r"));
        nav.Handle(new(TerminalKey.Enter));
        Assert.Equal("new/model-42:floor", saved);
    }

    [Fact]
    public void ScrollingEditorKeepsCaretInViewAndNeverSplitsUnicode()
    {
        var nav = Build();
        nav.Ask("Edit", new string('x', 160) + "e\u0301🐧尾", _ => Assert.Fail());
        nav.Handle(new(TerminalKey.Left));
        nav.Handle(new(TerminalKey.Backspace));
        nav.Handle(new(TerminalKey.Left));
        Assert.Equal(160, nav.Input!.Cursor);
        var line = Frame.EditLine(nav.Input, 18);
        Assert.Contains("\x1b[7me\u0301", line);
        Assert.InRange(XenoAtom.Ansi.AnsiText.GetVisibleWidth(line, 4), 1, 18);
        nav.Handle(new(TerminalKey.Delete));
        Assert.EndsWith("x尾", nav.Input.Value.ToString());
        nav.Handle(new(TerminalKey.Home));
        Assert.StartsWith("\x1b[7mx", Frame.EditLine(nav.Input, 18));
        nav.Ask("Key", "", _ => Assert.Fail(), true);
        nav.Handle(Key.TextKey("secret-only"));
        nav.Handle(new(TerminalKey.Left));
        Assert.DoesNotContain("secret", Frame.EditLine(nav.Input!, 18));
    }

    [Fact]
    public void DigitsAndSpacesInSearchSurviveResizeRefreshAndTabs()
    {
        var nav = Build();
        var rows = Enumerable.Range(0, 25).Select(n => new Choice("key" + n, "Qwen 4 " + n, () => nav.Message("Details"))).ToList();
        nav.Push(() => new("Models", rows), results: true);
        foreach (var c in "Qwen 4") nav.Handle(Key.TextKey(c.ToString()));
        for (int i = 0; i < 18; i++) nav.Handle(new(TerminalKey.Down));
        var frame = Frame.Render(nav, 80, 24, "cyan");
        Assert.Equal("key18", nav.Page.Selection);
        nav.Handle(new(TerminalKey.Enter));
        nav.Handle(new(TerminalKey.Tab));
        nav.Handle(new(TerminalKey.Tab, Shift: true));
        nav.Handle(new(TerminalKey.Escape));
        Assert.Equal("Qwen 4", nav.Page.Query);
        Assert.Equal(frame, Frame.Render(nav, 80, 24, "cyan"));
        rows.Reverse();
        Frame.Render(nav, 55, 15, "cyan");
        Assert.Equal("key18", nav.Page.Selection);
        nav.Handle(new(TerminalKey.Escape));
        Assert.Equal("", nav.Page.Query);
        Assert.False(nav.AtRoot);
        nav.Handle(new(TerminalKey.Escape));
        Assert.True(nav.AtRoot);
    }

    [Fact]
    public void NumberCanOpenButNeverApprove()
    {
        var nav = Build();
        bool acted = false;
        nav.Push(() => new("Menu", [new("a", "Remove", () => nav.Confirm("Remove?", [], "Remove", () => acted = true))]));
        nav.Handle(Key.TextKey("1"));
        nav.Handle(Key.TextKey("2"));
        nav.Handle(new(TerminalKey.Enter));
        Assert.False(acted);
        nav.Handle(Key.TextKey("1"));
        nav.Handle(new(TerminalKey.Down));
        nav.Handle(new(TerminalKey.Enter));
        Assert.True(acted);
    }

    [Fact]
    public void BackspaceRemovesOneWholeUnicodeCodePoint()
    {
        var nav = Build();
        nav.Handle(Key.TextKey("/"));
        nav.Handle(Key.TextKey("hi🐧"));
        nav.Handle(new(TerminalKey.Backspace));
        Assert.Equal("hi", nav.Page.Query);
        nav.Ask("Secret", "", _ => Assert.Fail(), true);
        nav.Handle(Key.TextKey("hi🐧"));
        nav.Handle(new(TerminalKey.Backspace));
        Assert.Equal("hi", nav.Input!.Value.ToString());
    }

    [Fact]
    public void MaskSecretsAndStripControlSequences()
    {
        var nav = Build();
        nav.Ask("\u001b[2JInput\u009b\u202e", "", _ => Assert.Fail(), true);
        var input = nav.Input!;
        nav.Handle(Key.TextKey("my-private-key"));
        var frame = string.Join('\n', Frame.Render(nav, 80, 24, "cyan"));
        Assert.DoesNotContain("private", frame, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[2J", frame, StringComparison.Ordinal);
        Assert.DoesNotContain("\u009b", frame, StringComparison.Ordinal);
        Assert.DoesNotContain("\u202e", frame, StringComparison.Ordinal);
        nav.Handle(new(TerminalKey.Tab));
        Assert.Null(nav.Input);
        Assert.Equal(0, input.Value.Length);
    }
}
