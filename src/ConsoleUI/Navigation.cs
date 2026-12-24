using System.Globalization;
using XenoAtom.Terminal;

namespace Litectl.ConsoleUI;

internal sealed record Choice(string Id, string Label, Action Open, string? Keywords = null, bool Warning = false, DeploymentItem? Item = null,
    string? Hint = null, bool Toggle = false);

internal sealed record View(string Title, IEnumerable<Choice> Choices, IEnumerable<string>? Lines = null,
    string? Hint = null, Action? Apply = null, string? Crumb = null, DeploymentList? List = null,
    HashSet<string>? Selected = null, Action? FilterMenu = null, Action? Refresh = null, string? Header = null, Action<Choice?>? Copy = null);

internal sealed class Page(Func<View> content, bool results = false, bool confirm = false)
{
    private string? label;
    public string Label => label ?? Title(Content());

    private static string Title(View view) => view.Crumb ?? view.Title;
    public View Content()
    {
        var view = content();
        label = Title(view);
        return view;
    }
    public bool Numbered(View view, int count) =>
        !Searching && !Confirm && view.Selected == null && count is > 0 and <= 10;

    public bool PreviewColor { get; set; }
    public bool Results { get; } = results;
    public bool Confirm { get; } = confirm;
    public bool Searching { get; set; } = results;
    public bool EscapeClearsSearch => Searching && (Query.Length > 0 || !Results);
    public string Query { get; set; } = "";
    public int Index { get; set; }
    public int Top { get; set; }
    public int Scroll { get; set; }
    public string? Selection { get; set; }

    public IEnumerable<Choice> Matches(View view)
    {
        var terms = Query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return view.Choices.Where(c => terms.All(term =>
            c.Label.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            c.Keywords?.Contains(term, StringComparison.OrdinalIgnoreCase) == true));
    }

    public Choice[] Filter(View view)
    {
        var choices = Matches(view).ToArray();
        int saved = Array.FindIndex(choices, c => c.Id == Selection);
        Index = Math.Clamp(saved >= 0 ? saved : Index, 0, Math.Max(0, choices.Length - 1));
        Selection = choices.ElementAtOrDefault(Index)?.Id;
        return choices;
    }

    public void Search(string query)
    {
        Query = query;
        Index = Top = 0;
        Selection = null;
    }
}

internal sealed class Editor(string title, string[] lines, bool secret, Action<string> accept)
{
    private readonly char[] buffer = new char[4096];
    private int length;
    public string Title => title;
    public string[] Lines => lines;
    public bool Secret => secret;
    public Action<string> Accept => accept;
    public ReadOnlySpan<char> Value => buffer.AsSpan(0, length);
    public int Cursor { get; private set; }

    public void Clear()
    {
        Array.Clear(buffer);
        Cursor = length = 0;
    }

    public void Insert(string text)
    {
        if (text.Length > buffer.Length - length) return;
        Value[Cursor..].CopyTo(buffer.AsSpan(Cursor + text.Length));
        text.CopyTo(buffer.AsSpan(Cursor));
        length += text.Length;
        Cursor += text.Length;
    }

    // Cursor offsets are UTF-16 indices. Move and erase complete text elements.
    private int Next(int at) => at == length ? length : at + StringInfo.GetNextTextElementLength(Value[at..]);

    private int Previous()
    {
        int start = 0;
        for (int next = Next(0); next < Cursor; next = Next(start)) start = next;
        return start;
    }

    private void Erase(int start, int end)
    {
        Value[end..].CopyTo(buffer.AsSpan(start));
        length -= end - start;
        buffer.AsSpan(length, end - start).Clear();
        Cursor = start;
    }

    public void Edit(TerminalKey key)
    {
        switch (key)
        {
            case TerminalKey.Home: Cursor = 0; break;
            case TerminalKey.End: Cursor = length; break;
            case TerminalKey.Left: Cursor = Previous(); break;
            case TerminalKey.Right: Cursor = Next(Cursor); break;
            case TerminalKey.Backspace: Erase(Previous(), Cursor); break;
            case TerminalKey.Delete: Erase(Cursor, Next(Cursor)); break;
        }
    }
}

internal readonly record struct Key(TerminalKey Code, string Text = "", bool Shift = false, bool Control = false, bool Paste = false)
{
    public static Key TextKey(string text) => new(TerminalKey.Unknown, text);
    public static Key From(TerminalEvent e) => e switch
    {
        TerminalKeyEvent k when k.Char?.ToString() is "\u007f" or "\b" => new(TerminalKey.Backspace),
        TerminalKeyEvent k => new(k.Key, k.Char?.ToString() ?? (k.Key == TerminalKey.Space ? " " : ""),
            k.Modifiers.HasFlag(TerminalModifiers.Shift), k.Modifiers.HasFlag(TerminalModifiers.Ctrl)),
        TerminalPasteEvent paste => new(TerminalKey.Unknown, paste.Text, Paste: true),
        TerminalSignalEvent => new(TerminalKey.Unknown, "c", Control: true),
        _ => new(TerminalKey.Unknown)
    };
    public bool Interrupt => !Paste && (Control && Text is "c" or "C" || Text == "\u0003");
}

// All changes to screen state happen on the event loop. No key is bound to a destructive action directly.
internal sealed class Navigation(params Page[] roots)
{
    private readonly Stack<Page>[] pages = roots.Select(page => new Stack<Page>([page])).ToArray();
    public int Tab { get; private set; }
    public Page Page => pages[Tab].Peek();
    public bool AtRoot => pages[Tab].Count == 1;
    public IEnumerable<string> Breadcrumbs()
    {
        foreach (var page in pages[Tab].Reverse().Skip(1)) yield return page.Label;
        if (Input != null) yield return Input.Title;
    }
    public bool QuitPrompt { get; private set; }
    public bool QuitSelected { get; private set; }
    public Editor? Input { get; private set; }
    public bool Quit { get; private set; }
    public int Visible { get; set; } = 9;
    public int BodyHeight { get; set; } = 5;
    public int MaxScroll { get; set; }
    public string Notice { get; set; } = "";

    private void AskToQuit() { QuitPrompt = true; QuitSelected = false; }
    public void Exit() { CancelEdit(); Quit = true; }
    public void Go(int tab) { CancelEdit(); QuitPrompt = false; Tab = tab; }
    public void Push(Func<View> content, bool results = false) => pages[Tab].Push(new(content, results));

    public void PopTo(Page page)
    {
        while (!AtRoot && Page != page) Back();
    }

    public void Back()
    {
        if (!AtRoot) pages[Tab].Pop();
    }

    public void Root()
    {
        CancelEdit();
        while (!AtRoot) Back();
    }

    public void Message(string title, params string[] lines) =>
        Push(() => new(title, [], lines, "[PgUp/PgDn] Scroll  [Esc] Back  [Ctrl+C] Quit"));

    public void Confirm(string title, string[] details, string action, Action accept, Choice? alternative = null, Choice[]? reviews = null)
    {
        pages[Tab].Push(new(() => new(title,
            [new("cancel", "Cancel", Back), new("accept", action, () => { Back(); accept(); }),
             .. alternative == null ? Array.Empty<Choice>() : [alternative with { Open = () => { Back(); alternative.Open(); } }], .. reviews ?? []], details), confirm: true));
    }

    public void Ask(string title, string initial, Action<string> next, bool secret = false, params string[] lines)
    {
        CancelEdit();
        Input = new(title, lines, secret, next);
        if (!secret) Input.Insert(initial);
    }

    public void CancelEdit()
    {
        Input?.Clear();
        Input = null;
    }

    public void Handle(Key key)
    {
        Notice = "";
        if (key.Interrupt)
        {
            AskToQuit();
            return;
        }
        if (QuitPrompt)
        {
            if (key.Code == TerminalKey.Escape) QuitPrompt = false;
            else if (key.Code is TerminalKey.Left or TerminalKey.Up) QuitSelected = false;
            else if (key.Code is TerminalKey.Right or TerminalKey.Down) QuitSelected = true;
            else if (key.Code == TerminalKey.Enter)
            {
                QuitPrompt = false;
                if (QuitSelected) Exit();
            }
            return;
        }
        if (key.Code == TerminalKey.Tab)
        {
            Go((Tab + (key.Shift ? pages.Length - 1 : 1)) % pages.Length);
            return;
        }
        if (Input is { } editor)
        {
            if (key.Code == TerminalKey.Escape) CancelEdit();
            else if (key.Code == TerminalKey.Enter)
            {
                var value = editor.Value.ToString();
                CancelEdit();
                editor.Accept(value);
            }
            else if (key.Control && key.Text is "u" or "U" or "\u0015") editor.Clear();
            else if (Printable(key)) editor.Insert(key.Text);
            else editor.Edit(key.Code);
            return;
        }

        var page = Page;
        var view = page.Content();
        // Legacy Ctrl+3 is indistinguishable from Esc. Preserve Esc in that case.
        if (!key.Paste)
        {
            key = key.Text switch
            {
                "2" when key.Control => new(TerminalKey.F2),
                "3" when key.Control => new(TerminalKey.F3),
                "4" when key.Control => new(TerminalKey.F4),
                "\0" => new(TerminalKey.F2),
                "\u001c" => new(TerminalKey.F4),
                _ => key
            };
        }
        if (key.Code == TerminalKey.F5 && view.Copy != null)
        {
            var matches = page.Filter(view);
            view.Copy(matches.ElementAtOrDefault(page.Index));
            return;
        }
        if (key.Code == TerminalKey.F3 && view.FilterMenu != null) { view.FilterMenu(); return; }
        if (key.Code == TerminalKey.F4 && view.Refresh != null) { view.Refresh(); return; }
        if (view.List is { } list)
        {
            if (key.Code == TerminalKey.F2) { list.Sort(); return; }
            if (key.Code == TerminalKey.F3) { list.Filters(); return; }
            if (key.Code == TerminalKey.F4 || key.Code == TerminalKey.Escape && view.Selected != null)
            {
                list.ToggleMode();
                return;
            }
        }
        if (key.Code == TerminalKey.Escape)
        {
            if (page.EscapeClearsSearch)
            {
                page.Search("");
                page.Searching = page.Results;
            }
            else if (AtRoot) AskToQuit();
            else Back();
            return;
        }
        if (page.Searching && key.Code == TerminalKey.Backspace)
        {
            if (page.Query.Length > 0)
            {
                int count = page.Query.Length > 1 && char.IsSurrogatePair(page.Query, page.Query.Length - 2) ? 2 : 1;
                page.Search(page.Query[..^count]);
            }
            return;
        }
        if (view.Selected is { } selected && !key.Paste)
        {
            if (key.Code == TerminalKey.Enter) { view.Apply?.Invoke(); return; }
            if (key.Control && key.Text is "a" or "A" || key.Text == "\u0001")
            {
                var matches = page.Filter(view).Where(c => c.Item?.Included != false).ToArray();
                bool clear = matches.All(c => selected.Contains(c.Id));
                foreach (var row in matches)
                    if (clear) selected.Remove(row.Id);
                    else selected.Add(row.Id);
                return;
            }
            if (key.Code == TerminalKey.Space || key.Text == " ")
            {
                var matches = page.Filter(view);
                if (matches.Length > 0) matches[page.Index].Open();
                return;
            }
        }
        if (page.Searching && Printable(key))
        {
            if (page.Query.Length + key.Text.Length <= 256) page.Search(page.Query + key.Text);
            return;
        }
        if (!page.Confirm && !key.Paste && key.Text == "/") { page.Searching = true; return; }

        var choices = page.Filter(view);
        int n = choices.Length;
        int delta = key.Code switch
        {
            TerminalKey.Down => 1, TerminalKey.Up => -1,
            TerminalKey.Home => -n, TerminalKey.End => n,
            TerminalKey.PageDown when MaxScroll == 0 => Visible,
            TerminalKey.PageUp when MaxScroll == 0 => -Visible,
            _ => 0
        };
        if (delta != 0 && n > 0)
        {
            page.Index = Math.Clamp(page.Index + delta, 0, n - 1);
            page.Selection = choices[page.Index].Id;
        }
        else if (key.Code is TerminalKey.PageDown or TerminalKey.PageUp)
        {
            int step = Math.Max(1, BodyHeight - 1);
            page.Scroll = Math.Clamp(page.Scroll + (key.Code == TerminalKey.PageDown ? step : -step), 0, MaxScroll);
        }
        else if (key.Code == TerminalKey.F2) view.Apply?.Invoke();
        else if (!key.Paste && (key.Code == TerminalKey.Space || key.Text == " ") && n > 0 && choices[page.Index].Toggle)
            choices[page.Index].Open();
        else if (key.Code == TerminalKey.Enter && !page.Searching && n == 0) Back();
        else if (key.Code == TerminalKey.Enter && n > 0) choices[page.Index].Open();
        else if (page.Numbered(view, n) && !key.Paste && key.Text is [>= '0' and <= '9'])
        {
            int offset = key.Text == "0" ? 9 : key.Text[0] - '1';
            if (offset >= Visible || page.Top + offset >= n) return;
            page.Index = page.Top + offset;
            page.Selection = choices[page.Index].Id;
            choices[page.Index].Open();
        }
    }

    private static bool Printable(Key key) => !key.Control && key.Text is { Length: > 0 } && !key.Text.Any(char.IsControl);
}
