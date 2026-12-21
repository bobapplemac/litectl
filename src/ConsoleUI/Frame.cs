using System.Globalization;
using System.Text;
using XenoAtom.Ansi;

namespace Litectl.ConsoleUI;

internal static class Frame
{
    private static readonly string[] Tabs = ["Models", "Deployments", "Providers", "Settings"];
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
        if (columns < 36 || rows < 10) return [Crop("Enlarge terminal · Ctrl+C exits", columns - 1)];
        int width = columns - 4;
        var screen = new string[rows];
        Array.Fill(screen, "");
        int code = color switch { "green" => 32, "yellow" => 33, "blue" => 34, "magenta" => 35, "white" => 37, _ => 36 };
        string accent = Environment.GetEnvironmentVariable("NO_COLOR") == null ? $"\x1b[{code}m" : "";
        const string margin = "  ";
        var header = margin + string.Join("   ", Tabs.Select((tab, i) => i == nav.Tab ? Bold + accent + "\x1b[4m" + tab + Reset : tab));
        int gap = width - AnsiText.GetVisibleWidth(header, 4) - Program.Revision.Length - 6;
        screen[0] = gap > 2 ? header + new string(' ', gap) + Dim + "litectl " + Plain(Program.Revision) + Reset
            : columns > 52 ? header : margin + Bold + accent + Tabs[nav.Tab] + Reset + "    Tab / Shift+Tab";

        void Line(int index, string text, string style = "") => screen[index] = margin + style + Crop(text, width) + Reset;
        int r = 2, end = rows - 3;
        string footer;
        if (nav.Input is { } edit)
        {
            Line(r++, edit.Title, Bold);
            foreach (var line in Wrap(edit.Lines, width).Take(Math.Max(0, end - r - 3))) Line(r++, line);
            r++;
            string value = edit.Secret ? new string('*', Math.Min(width - 5, edit.Value.Length)) : edit.Value.ToString();
            if (value.Length > width - 5) value = value[^(width - 5)..];
            Line(r, "> " + value + "_", accent);
            footer = "Enter continue   Esc cancel   Ctrl+U clear";
        }
        else
        {
            var page = nav.Page;
            var view = page.Content();
            var choices = page.Filter(view);
            int n = choices.Length;
            Line(r++, view.Title + (page.Searching ? $"   {n} results" : ""), Bold);
            if (page.Searching) Line(r++, "Search  " + page.Query + "_", accent);
            var body = Wrap(view.Lines ?? [], width).ToArray();
            int space = end - r;
            int limit = Math.Max(1, space - Math.Min(Math.Max(1, n), Math.Min(6, space / 2)) - 1);
            nav.BodyHeight = Math.Min(body.Length, limit);
            nav.MaxScroll = Math.Max(0, body.Length - nav.BodyHeight);
            page.Scroll = Math.Clamp(page.Scroll, 0, nav.MaxScroll);
            foreach (string line in body.Skip(page.Scroll).Take(nav.BodyHeight)) Line(r++, line);
            if (nav.MaxScroll > 0) Line(r, $"PgUp / PgDn   lines {page.Scroll + 1}-{page.Scroll + nav.BodyHeight} of {body.Length}", Dim);
            r++;
            nav.Visible = Math.Max(1, end - r);
            page.Top = Math.Clamp(page.Top, Math.Max(0, page.Index - nav.Visible + 1), page.Index);
            page.Top = Math.Min(page.Top, Math.Max(0, n - nav.Visible));
            if (n == 0) Line(r, "No matches", Dim);
            for (int i = 0; i < nav.Visible && i + page.Top < n; i++)
            {
                bool focus = page.Index == i + page.Top;
                string number = page.Searching || page.Confirm ? "" : i < 9 ? $"{i + 1}  " : "   ";
                Line(r++, (focus ? "> " : "  ") + number + choices[i + page.Top].Label, focus ? Bold + accent : "");
            }
            footer = page.Confirm ? "Up/Down select   Enter confirm   Esc cancel"
                : page.Searching ? "Type to filter   Enter open   Esc clear/back   Tab switch"
                : nav.AtRoot ? "1-9 choose   / search   Enter open   Tab / Shift+Tab switch   Q quit"
                : "1-9 choose   / search   Enter open   Esc back   Tab switch";
            if (view.Hint != null && !page.Searching) footer = view.Hint;
            if (n > nav.Visible) footer = $"{page.Index + 1}/{n}   " + footer;
        }

        Line(rows - 2, busy ?? (nav.Notice.Length > 0 ? nav.Notice : status), accent);
        Line(rows - 1, busy != null ? "Esc cancel" : footer, Dim);
        return screen;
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
