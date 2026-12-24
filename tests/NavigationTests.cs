using Litectl.ConsoleUI;
using XenoAtom.Terminal;

namespace Litectl.Tests;

public class NavigationTests
{
    [Fact]
    public void CatalogShortcutsLeaveSearchAndPastedTextAlone()
    {
        int sort = 0, filter = 0, refresh = 0;
        var nav = new Navigation(new Page(() => new("Catalog", [], Apply: () => sort++,
            FilterMenu: () => filter++, Refresh: () => refresh++), results: true));
        nav.Handle(Key.TextKey("ofr 234"));
        nav.Handle(new(TerminalKey.Unknown, "3", Control: true, Paste: true));
        foreach (string text in new[] { "2", "3", "4" })
            nav.Handle(new(TerminalKey.Unknown, text, Control: true));
        Assert.Equal((1, 1, 1), (sort, filter, refresh));
        Assert.Equal("ofr 234", nav.Page.Query);
    }

    [Fact]
    public void OldUnrestrictedDefaultDoesNotOptIntoPublicCatalogs()
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<ViewPreferences>(
            """{"connectedOnly":false,"hideAdded":true,"catalogSort":2}""", Disk.Json)!;
        Assert.False(old.AllProviders);
        Assert.True(old.HideAdded);
        Assert.Equal(2, old.CatalogSort);
        var saved = System.Text.Json.JsonSerializer.Serialize(old with { AllProviders = true }, Disk.Json);
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<ViewPreferences>(saved, Disk.Json)!.AllProviders);
        Assert.DoesNotContain("connectedOnly", saved);
    }

    private static Navigation Build()
    {
        var root = new Page(() => new("Testing", []));
        return new Navigation(root, new(() => new("Other", [])));
    }

    [Fact]
    public void SelectedHintAndSearchSurviveDirectDetailNavigation()
    {
        var nav = Build();
        nav.Push(() => new("Catalog", [
            new("other", "Other", () => { }),
            new("base", "DeepSeek", () => { }, Hint: "[Enter] Compare"),
            new("variant", "DeepSeek (Uncensored)", () => nav.Message("Details"), Hint: "[Enter] Details")
        ], Hint: "[Esc] Back", Apply: () => { }), results: true);
        string Footer() => Frame.Render(nav, 100, 24, "blue")[^1];
        nav.Handle(Key.TextKey("deep"));
        Assert.Contains("[Enter] Compare", Footer());
        nav.Handle(new(TerminalKey.Down));
        Assert.Contains("[Enter] Details", Footer());
        nav.Handle(new(TerminalKey.Enter));
        Assert.Equal("Details", nav.Page.Label);
        nav.Handle(new(TerminalKey.Escape));
        Assert.Equal("deep", nav.Page.Query);
        Assert.Equal("variant", nav.Page.Selection);
        Assert.Contains("[Enter] Details", Footer());
        nav.Handle(Key.TextKey("xyz"));
        Assert.DoesNotContain("[Enter]", Footer());
    }

    [Fact]
    public void RootEscapeAsksOnEveryTabAndOnlyConfirmationQuits()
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
            Assert.Empty(nav.Breadcrumbs());
        }
        nav.Handle(new(TerminalKey.Escape));
        nav.Handle(new(TerminalKey.Down));
        nav.Handle(new(TerminalKey.Enter));
        Assert.True(nav.Quit);
    }

    [Fact]
    public void QNeverQuitsAndInterruptRequiresExplicitConfirmation()
    {
        var nav = Build();
        nav.Handle(Key.TextKey("q"));
        nav.Push(() => new("Details", []));
        nav.Handle(Key.TextKey("Q"));
        Assert.False(nav.Quit);
        Assert.False(nav.QuitPrompt);
        nav.Handle(new(TerminalKey.Unknown, "c", Control: true));
        Assert.True(nav.QuitPrompt);
        Assert.False(nav.QuitSelected);
        nav.Handle(new(TerminalKey.Right));
        nav.Handle(Key.TextKey("q"));
        Assert.False(nav.Quit);
        Assert.True(nav.QuitPrompt);
        nav.Handle(Key.TextKey("\u0003"));
        nav.Handle(new(TerminalKey.Enter));
        Assert.False(nav.Quit);
        Assert.False(nav.QuitPrompt);
        Assert.Equal("Details", nav.Page.Label);
        nav.Handle(Key.TextKey("\u0003"));
        nav.Handle(new(TerminalKey.Right));
        nav.Handle(new(TerminalKey.Enter));
        Assert.True(nav.Quit);
    }

    [Fact]
    public void QuitPromptPreservesSearchAndMaskedEditUntilConfirmed()
    {
        var nav = Build();
        nav.Push(() => new("Search", []), results: true);
        nav.Handle(Key.TextKey("Qwen"));
        nav.Handle(Key.TextKey("\u0003"));
        Assert.True(nav.QuitPrompt);
        nav.Handle(new(TerminalKey.Escape));
        Assert.Equal("Qwen", nav.Page.Query);
        nav.Ask("Key", "", _ => Assert.Fail(), true);
        nav.Handle(Key.TextKey("qQ"));
        nav.Handle(new(TerminalKey.Left));
        var editor = nav.Input!;
        nav.Handle(Key.TextKey("\u0003"));
        Assert.True(nav.QuitPrompt);
        Assert.DoesNotContain("qQ", string.Join(' ', Frame.Render(nav, 80, 24, "blue")));
        nav.Handle(new(TerminalKey.Enter));
        Assert.Same(editor, nav.Input);
        Assert.Equal(1, editor.Cursor);
        Assert.Equal("qQ", editor.Value.ToString());
        nav.Handle(Key.TextKey("\u0003"));
        nav.Handle(new(TerminalKey.Right));
        nav.Handle(new(TerminalKey.Enter));
        Assert.True(nav.Quit);
        Assert.Null(nav.Input);
        Assert.True(editor.Value.IsEmpty);
    }

    [Fact]
    public void BreadcrumbsTrackEachTabAndNeverIncludeQueriesOrInput()
    {
        var nav = Build();
        nav.Handle(Key.TextKey("/"));
        nav.Handle(Key.TextKey("Q"));
        nav.Push(() => new("Search", []), results: true);
        nav.Handle(Key.TextKey("4"));
        nav.Message("Review");
        nav.Ask("Model name", "lab/model", _ => Assert.Fail());
        Assert.Equal(["Search", "Review", "Model name"], nav.Breadcrumbs());
        var trail = Frame.Render(nav, 80, 24, "blue")[1];
        Assert.Contains("Models > Search > Review > ", trail);
        Assert.Contains("Model name", trail);
        Assert.DoesNotContain("lab/model", trail);
        nav.Handle(new(TerminalKey.Escape));
        nav.Handle(new(TerminalKey.Tab));
        Assert.Empty(nav.Breadcrumbs());
        nav.Handle(new(TerminalKey.Tab, Shift: true));
        for (int i = 4; i > 0; i--)
        {
            Assert.Equal(i switch { 4 => 2, 3 or 2 => 1, _ => 0 }, nav.Breadcrumbs().Count());
            nav.Handle(new(TerminalKey.Escape));
        }
        Assert.True(nav.AtRoot);
        Assert.False(nav.QuitPrompt);
        Assert.False(nav.Quit);
    }

    [Fact]
    public void NarrowBreadcrumbsPreserveRootAndCurrentAndSanitizeLabels()
    {
        var nav = Build();
        nav.Push(() => new("All visible", []));
        nav.Push(() => new(new string('界', 40), []));
        nav.Message("Edit\u001btitle");
        var line = Frame.Render(nav, 36, 15, "cyan")[1];
        Assert.Contains("Models > ... > ", line);
        Assert.Contains("Edit title", line);
        Assert.True(XenoAtom.Ansi.AnsiText.GetVisibleWidth(line, 4) <= 34);
        nav.Back();
        Assert.True(XenoAtom.Ansi.AnsiText.GetVisibleWidth(Frame.Render(nav, 36, 15, "cyan")[1], 4) <= 34);
        nav.Back();
        Assert.Contains("All visible", Frame.Render(nav, 80, 24, "cyan")[1]);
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

    [Fact]
    public void BulkKeysRespectFilterAndNeverUseNumericShortcuts()
    {
        var nav = Build();
        HashSet<string> selected = [];
        int reviews = 0;
        string[] ids = ["alpha", "beta1", "beta2"];
        nav.Push(() => new("Pick", ids.Select(id => new Choice(id, "[ ] " + id, () =>
        {
            if (!selected.Remove(id)) selected.Add(id);
        })), Apply: () => reviews++, Selected: selected));
        Assert.Contains("> [ ] alpha", string.Join('\n', Frame.Render(nav, 100, 24, "blue")));
        nav.Handle(Key.TextKey("2"));
        Assert.Empty(selected);
        nav.Handle(new(TerminalKey.Space));
        nav.Handle(new(TerminalKey.Down));
        nav.Handle(Key.TextKey(" "));
        nav.Handle(Key.TextKey("/"));
        nav.Handle(Key.TextKey("beta"));
        nav.Handle(new(TerminalKey.Unknown, "a", Control: true));
        Assert.Equal(3, selected.Count);
        nav.Handle(Key.TextKey("\u0001"));
        Assert.Equal("alpha", Assert.Single(selected));
        nav.Handle(Key.TextKey("2"));
        nav.Handle(new(TerminalKey.Space));
        Assert.Contains("beta2", selected);
        nav.Handle(new(TerminalKey.Enter));
        Assert.Equal(1, reviews);
        Assert.Equal(2, selected.Count);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(11)]
    public void OnlySmallMenusGetNumbers(int count)
    {
        var nav = Build();
        int opened = 0;
        nav.Push(() => new("Menu", Enumerable.Range(1, count).Select(i => new Choice($"{i}", $"Row {i}", () => opened = i))));
        string frame = string.Join('\n', Frame.Render(nav, 100, 24, "blue"));
        Assert.Equal(count == 10, frame.Contains("0  Row 10"));
        nav.Handle(Key.TextKey("1"));
        nav.Handle(Key.TextKey("0"));
        Assert.Equal(count == 10 ? 10 : 0, opened);
    }
}
