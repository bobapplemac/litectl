using System.Globalization;
using System.Text;
using XenoAtom.Ansi;

namespace Litectl.ConsoleUI;

internal static partial class Frame
{
    private static readonly string[] Tabs = ["Models", "Catalog", "Providers", "Settings"];
    private const string Reset = "\x1b[0m";
    private const string Bold = "\x1b[1m";
    private const string Dim = "\x1b[2m";

    public static string Plain(string data)
    {
        var clean = new StringBuilder();
        foreach (Rune rune in data.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) clean.Append(' ');
            else clean.Append(rune);
        }
        return clean.ToString();
    }

    private static string Crop(string text, int width) => AnsiText.Truncate(Plain(text), width, "...", false, 4);

    public static string[] Render(Navigation nav, int columns, int rows, string color, string status = "", string? busy = null)
    {
        columns = Math.Clamp(columns, 1, 400);
        rows = Math.Clamp(rows, 1, 200);
        if (columns < 36 || rows < 10)
        {
            string prompt = nav.QuitSelected ? "Quit litectl?  Cancel  > Quit" : "Quit litectl?  > Cancel  Quit";
            return [Crop(nav.QuitPrompt ? prompt : "Enlarge terminal · [Ctrl+C] Quit", columns - 1)];
        }
        int width = columns - 4;
        var screen = new string[rows];
        Array.Fill(screen, "");
        if (nav.Page.PreviewColor && nav.Page.Selection is { } preview) color = preview;
        int code = color switch { "green" => 32, "yellow" => 33, "blue" => 34, "magenta" => 35, "white" => 37, _ => 36 };
        string accent = Environment.GetEnvironmentVariable("NO_COLOR") == null ? $"\x1b[{code}m" : "";
        const string margin = "  ";
        var header = margin + string.Join("   ", Tabs.Select((tab, i) => i == nav.Tab ? Bold + accent + "\x1b[4m" + tab + Reset : tab));
        string location = $"litectl {Program.Revision}";
        if (AnsiText.GetVisibleWidth(header, 4) + location.Length + 4 > columns)
            header = margin + Bold + accent + Tabs[nav.Tab] + Reset + "    [Tab/Shift+Tab]";
        int gap = columns - 2 - AnsiText.GetVisibleWidth(header, 4) - location.Length;
        screen[0] = gap >= 1 ? header + new string(' ', gap) + Dim + Plain(location) + Reset : header;

        void Line(int index, string text, string style = "") => screen[index] = margin + style + Crop(text, width) + Reset;
        var current = nav.Input == null ? nav.Page.Content() : null;
        bool clipped = false;
        if (!nav.AtRoot || nav.Input != null)
            screen[1] = margin + Trail(Tabs[nav.Tab], nav.Breadcrumbs(), width, accent, out clipped);

        int r = 2, end = rows - 3;
        string footer;
        if (nav.Input is { } edit)
        {
            if (clipped) Line(r++, edit.Title, Bold);
            foreach (var line in Wrap(edit.Lines, width).Take(Math.Max(0, end - r - 3))) Line(r++, line);
            r++;
            screen[r] = margin + accent + "> " + EditLine(edit, width - 2) + Reset;
            footer = "[←/→] Move  [Home/End] Jump  [Ctrl+U] Clear  [Enter] Next  [Esc] Cancel";
        }
        else
        {
            var page = nav.Page;
            var view = current!;
            var choices = page.Filter(view);
            int n = choices.Length;
            if (view.List is { } list)
            {
                string summary = view.Selected == null ? $"{n} {(n == 1 ? "model" : "models")} · {choices.Count(c => c.Item!.Included)} included in sync"
                    : $"{view.Selected.Count} selected · {n} visible";
                Line(r++, $"{summary} · Sort by {list.SortLabel}", Dim);
            }
            else if (nav.AtRoot && nav.Tab == 0 && !page.Searching) r++;
            else if (nav.AtRoot || clipped || view.Crumb != null)
                Line(r++, view.Title + (page.Searching ? $"   {n} results" : ""), Bold);
            else if (page.Searching) Line(r++, $"{n} results", Dim);
            else r++;
            if (page.Searching) Line(r++, "Search  " + page.Query + "_", accent);
            var body = Wrap(view.Lines ?? [], width).ToArray();
            int space = end - r;
            int limit = Math.Max(1, space - Math.Min(Math.Max(1, n), Math.Min(6, space / 2)) - 1);
            nav.BodyHeight = Math.Min(body.Length, limit);
            nav.MaxScroll = Math.Max(0, body.Length - nav.BodyHeight);
            page.Scroll = Math.Clamp(page.Scroll, 0, nav.MaxScroll);
            foreach (string line in body.Skip(page.Scroll).Take(nav.BodyHeight)) Line(r++, line);
            if (nav.MaxScroll > 0) Line(r, $"[PgUp/PgDn] Lines {page.Scroll + 1}-{page.Scroll + nav.BodyHeight} of {body.Length}", Dim);
            var table = view.List != null ? new DeploymentTable(choices, page.Index, width, end - r - 1, view.Selected) : null;
            if (table != null) Line(r, table.Header, Bold);
            else if (view.Header != null) Line(r, view.Header, Bold);
            r++;
            int extra = table?.ExpandSelection == true ? 1 : 0;
            nav.Visible = Math.Max(1, (end - r - extra) / (table?.Height ?? 1));
            page.Top = Math.Clamp(page.Top, Math.Max(0, page.Index - nav.Visible + 1), page.Index);
            page.Top = Math.Min(page.Top, Math.Max(0, n - nav.Visible));
            if (n == 0 && page.Searching) Line(r, "No matches", Dim);
            for (int i = 0; i < nav.Visible && i + page.Top < n; i++)
            {
                bool focus = page.Index == i + page.Top;
                if (table != null)
                {
                    table.Draw(screen, r, choices[i + page.Top], focus, accent);
                    r += table.Height + (focus ? extra : 0);
                    continue;
                }
                string number = page.Numbered(view, n) ? $"{(i + 1) % 10}  " : "";
                Line(r++, (focus ? "> " : "  ") + number + choices[i + page.Top].Label, focus ? Bold + accent : choices[i + page.Top].Warning && accent != "" ? "\x1b[33m" : "");
            }
            string shortcut = page.Numbered(view, n) ? (n == 10 ? "[1–9,0] " : n == 1 ? "[1] " : $"[1–{n}] ") : "";
            footer = page.Confirm ? "[↑/↓] Select  [Enter] Confirm  [Esc] Cancel  [Ctrl+C] Quit"
                : page.Searching ? "Type to filter  [Enter] Open  [Esc] Clear/back  [Tab] Switch"
                : nav.AtRoot ? shortcut + "[Enter] Open  [/] Search  [Tab] Switch  [Ctrl+C] Quit"
                : shortcut + "[Enter] Open  [/] Search  [Esc] Back  [Tab] Switch  [Ctrl+C] Quit";
            if (n == 0 && !page.Searching) footer = "[Enter/Esc] Back  [Ctrl+C] Quit";
            if (view.Hint != null && (!page.Searching || view.Apply != null)) footer = view.Hint;
            if (n > 0 && choices[page.Index].Hint is { } hint) footer = hint;
            if (n > nav.Visible) footer = $"{page.Index + 1}/{n}   " + footer;
        }

        Line(rows - 2, busy ?? (nav.Notice.Length > 0 ? nav.Notice : status), accent);
        Line(rows - 1, busy != null ? "[Esc/Ctrl+C] Cancel" : footer, Dim);
        if (nav.QuitPrompt)
        {
            int middle = rows / 2;
            string pad = new(' ', (columns - 30) / 2);
            string border = pad + Dim + "+----------------------------+" + Reset;
            screen[middle - 2] = screen[middle + 2] = border;
            screen[middle - 1] = pad + "|       " + Bold + "Quit litectl?" + Reset + "        |";
            screen[middle] = pad + "|                            |";
            string Button(string title, bool selected) => selected ? accent + Bold + "> " + title + Reset : "  " + title;
            screen[middle + 1] = pad + "|    " + Button("Cancel", !nav.QuitSelected)
                + "     " + Button("Quit", nav.QuitSelected) + "     |";
            Line(rows - 1, "[←/→] Choose  [Enter] Select  [Esc] Cancel", Dim);
        }
        return screen;
    }

    private static string Trail(string root, IEnumerable<string> path, int width, string accent, out bool clipped)
    {
        var labels = path.Select(Plain).ToArray();
        string current = labels[^1];
        string prefix = root + " > ";
        int Width(string value) => AnsiText.GetVisibleWidth(value, 4);
        // Keep the tab and current screen, then fit as many recent parents as possible.
        for (int first = 0; first < labels.Length; first++)
        {
            var parents = first == 0 ? root : root + " > ...";
            prefix = string.Join(" > ", labels[first..^1].Prepend(parents)) + " > ";
            if (Width(prefix) + Width(current) <= width) break;
        }
        clipped = Width(prefix) + Width(current) > width;
        return Dim + prefix + Reset + Bold + accent + Crop(current, width - Width(prefix)) + Reset;
    }

    internal static string EditLine(Editor editor, int width)
    {
        // Never construct a plaintext copy of a masked field for rendering.
        var value = editor.Secret ? new string('*', editor.Value.Length) : editor.Value.ToString();
        var left = Plain(value[..editor.Cursor]);
        var right = Plain(value[editor.Cursor..]);
        int at = right.Length == 0 ? 0 : StringInfo.GetNextTextElementLength(right);
        string caret = at == 0 ? "_" : right[..at];
        int remaining = width - AnsiText.GetVisibleWidth(caret, 4);
        if (AnsiText.GetVisibleWidth(left, 4) > remaining)
        {
            int used = 1;
            int first = left.Length;
            foreach (int i in StringInfo.ParseCombiningCharacters(left).Reverse())
            {
                used += AnsiText.GetVisibleWidth(left.AsSpan(i, first - i), 4);
                if (used > remaining - (right.Length > at ? width / 3 : 0)) break;
                first = i;
            }
            left = "<" + left[first..];
        }
        remaining -= AnsiText.GetVisibleWidth(left, 4);
        var tail = remaining <= 0 ? "" : AnsiText.Truncate(right[at..], remaining, ">", false, 4);
        return left + (at == 0 ? caret : "\x1b[7m" + caret + "\x1b[27m") + tail;
    }

    private static IEnumerable<string> Wrap(IEnumerable<string> lines, int width)
    {
        foreach (var line in lines)
        {
            if (line.Length == 0) { yield return ""; continue; }
            foreach (var part in AnsiText.Wrap(Plain(line), width, false, 4)) yield return part;
        }
    }

    public static string Paint(string[] next, string[]? previous)
    {
        var buffer = new StringBuilder();
        if (previous?.Length != next.Length) { buffer.Append("\x1b[2J"); previous = null; }
        for (int i = 0; i < next.Length; i++)
        {
            if (next[i] == previous?[i]) continue;
            buffer.Append("\x1b[").Append(i + 1).Append(";1H\x1b[2K").Append(next[i]);
        }
        return buffer.ToString();
    }
}
