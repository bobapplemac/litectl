using XenoAtom.Ansi;

namespace Litectl.ConsoleUI;

internal static partial class Frame
{
    private static int Cells(string value) => AnsiText.GetVisibleWidth(Plain(value), 4);

    internal static string CatalogCell(string title, int width)
    {
        int start = title.LastIndexOf(" (", StringComparison.Ordinal);
        if (start > 0 && title.EndsWith(')') && Cells(title) > width)
        {
            var suffix = title[start..];
            int room = width - Cells(suffix);
            if (room > 3) return Cell(title[..start], room) + suffix;
        }
        return Cell(title, width);
    }

    internal static string Cell(string value, int width)
    {
        var text = Crop(value, width);
        return text + new string(' ', Math.Max(0, width - Cells(text)));
    }

    private sealed class DeploymentTable
    {
        private readonly int width;
        private readonly HashSet<string>? selection;
        private readonly string indent;
        private readonly int titleWidth;
        public int Height { get; }
        public bool ExpandSelection { get; }
        public string Header => Height == 1 ? indent + Cell("Display name", titleWidth) + "  Model path" : "";

        public DeploymentTable(Choice[] choices, int selected, int available, int lines, HashSet<string>? selection)
        {
            this.selection = selection;
            indent = selection == null ? "  " : "      ";
            width = available - indent.Length;
            Height = width < 90 && lines >= 2 ? 2 : 1;
            int title = choices.Select(c => Cells(c.Label)).DefaultIfEmpty(0).Max();
            titleWidth = Math.Clamp(title, 12, (width - 2) * 55 / 100);
            // Use an extra line only when the focused name or path would be cut off.
            if (Height == 1 && lines >= 2 && choices.ElementAtOrDefault(selected)?.Item is { } item)
                ExpandSelection = Cells(item.Title) > titleWidth ||
                    Cells(item.Path) + BadgeWidth(item) > width - titleWidth - 2;
        }

        private static int BadgeWidth(DeploymentItem item) => item.Status == "" ? 0 : Cells(item.Status) + 2;

        public void Draw(string[] screen, int line, Choice choice, bool selected, string accent)
        {
            var item = choice.Item!;
            string marker = selected ? "> " : "  ";
            if (selection != null) marker += !item.Included ? "[-] " : selection.Contains(choice.Id) ? "[x] " : "[ ] ";
            string style = selected ? Bold + accent : "";
            string color = accent == "" ? "" : item.Alert ? "\x1b[31m" : "\x1b[33m";
            bool stacked = Height == 2 || selected && ExpandSelection;
            int badgeWidth = Math.Min(BadgeWidth(item), width - (stacked ? 6 : titleWidth + 6));
            string badge = badgeWidth <= 0 ? "" : Reset + color + "  " + Crop(item.Status, badgeWidth - 2);
            if (stacked)
            {
                screen[line] = "  " + style + marker + Cell(item.Title, width - badgeWidth) + badge + Reset;
                screen[line + 1] = "  " + indent + Dim + Crop(item.Path, width) + Reset;
                return;
            }
            int pathWidth = width - titleWidth - 2 - badgeWidth;
            screen[line] = "  " + style + marker + Cell(item.Title, titleWidth) + "  " +
                Cell(item.Path, pathWidth) + badge + Reset;
        }
    }
}
