using System.Text;
using XenoAtom.Terminal;

namespace Litectl.ConsoleUI;

internal sealed record Choice(string Id, string Label, Action Open, string? Keywords = null, Action? Toggle = null);

internal sealed record View(string Title, IEnumerable<Choice> Choices, IEnumerable<string>? Lines = null,
    string? Hint = null, Action? Apply = null);

internal sealed class Page(Func<View> content, bool results = false, bool confirm = false)
{
    public Func<View> Content { get; } = content;
    public bool Results { get; } = results;
    public bool Confirm { get; } = confirm;
    public bool Searching { get; set; } = results;
    public string Query { get; set; } = "";
    public int Index { get; set; }
    public int Top { get; set; }
    public int Scroll { get; set; }
    public string? Selection { get; set; }

    public Choice[] Filter(View view)
    {
        var terms = Query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var choices = view.Choices.Where(c => terms.All(term =>
            c.Label.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            c.Keywords?.Contains(term, StringComparison.OrdinalIgnoreCase) == true)).ToArray();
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

internal sealed record Editor(string Title, string[] Lines, bool Secret, Action<string> Accept)
{
    public StringBuilder Value { get; } = new();
    public void Clear()
    {
        for (int i = 0; i < Value.Length; i++) Value[i] = '\0';
        Value.Clear();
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
    public bool Interrupt => Control && Text is "c" or "C" || Text == "\u0003";
}

// All changes to screen state happen on the event loop. No key is bound to a destructive action directly.
internal sealed class Navigation(params Page[] roots)
{
    private readonly Stack<Page>[] pages = roots.Select(page => new Stack<Page>([page])).ToArray();
    public int Tab { get; private set; }
    public Page Page => pages[Tab].Peek();
    public bool AtRoot => pages[Tab].Count == 1;
    public Editor? Input { get; private set; }
    public bool Quit { get; private set; }
    public int Visible { get; set; } = 9;
    public int BodyHeight { get; set; } = 5;
    public int MaxScroll { get; set; }
    public string Notice { get; set; } = "";

    public void Exit() { CancelEdit(); Quit = true; }
    public void Go(int tab) { CancelEdit(); Tab = tab; }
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
        Push(() => new(title, [new("back", "Back", Back)], lines));

    public void Confirm(string title, string[] details, string action, Action accept)
    {
        pages[Tab].Push(new(() => new(title,
            [new("cancel", "Cancel", Back), new("accept", action, () => { Back(); accept(); })], details), confirm: true));
    }

    public void Ask(string title, string initial, Action<string> next, bool secret = false, params string[] lines)
    {
        CancelEdit();
        Input = new(title, lines, secret, next);
        if (!secret) Input.Value.Append(initial);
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
            if (Input != null) CancelEdit();
            else Quit = true;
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
            else if (key.Code == TerminalKey.Backspace && editor.Value.Length != 0)
            {
                int count = editor.Value.Length > 1 && char.IsSurrogatePair(editor.Value[^2], editor.Value[^1]) ? 2 : 1;
                for (int i = 0; i < count; i++)
                {
                    editor.Value[^1] = '\0';
                    editor.Value.Length--;
                }
            }
            else if (key.Control && key.Text is "u" or "U" or "\u0015") editor.Clear();
            else if (Printable(key) && editor.Value.Length + key.Text.Length <= 4096) editor.Value.Append(key.Text);
            return;
        }

        var page = Page;
        if (key.Code == TerminalKey.Escape)
        {
            if (page.Searching && (page.Query.Length > 0 || !page.Results))
            {
                page.Search("");
                page.Searching = page.Results;
            }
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
        if (page.Searching && Printable(key))
        {
            if (page.Query.Length + key.Text.Length <= 256) page.Search(page.Query + key.Text);
            return;
        }
        if (!page.Confirm && !key.Paste && key.Text == "/") { page.Searching = true; return; }
        if (!page.Searching && AtRoot && !key.Paste && key.Text is "q" or "Q") { Quit = true; return; }

        var view = page.Content();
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
        else if (key.Code == TerminalKey.Enter && n > 0) choices[page.Index].Open();
        else if (!page.Searching && key.Text == " " && !key.Paste && n > 0) choices[page.Index].Toggle?.Invoke();
        else if (!page.Confirm && !page.Searching && !key.Paste && key.Text is [>= '1' and <= '9'])
        {
            int offset = key.Text[0] - '1';
            if (offset >= Visible || page.Top + offset >= n) return;
            page.Index = page.Top + offset;
            page.Selection = choices[page.Index].Id;
            choices[page.Index].Open();
        }
    }

    private static bool Printable(Key key) => !key.Control && key.Text is { Length: > 0 } && !key.Text.Any(char.IsControl);
}
