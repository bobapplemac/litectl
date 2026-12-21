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
