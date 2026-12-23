using XenoAtom.Ansi;

namespace Litectl.ConsoleUI;

internal static partial class Frame
{
    public const int DialogDelay = 250;

    private static string Accent(string color)
    {
        int code = color switch { "green" => 32, "yellow" => 33, "blue" => 34, "magenta" => 35, "white" => 37, _ => 36 };
        return Environment.GetEnvironmentVariable("NO_COLOR") == null ? $"\x1b[{code}m" : "";
    }

    public static string[] Activity(string[] page, int columns, string color, long now, string? title,
        long elapsed, WorkProgress? progress, bool cancelling, bool refreshing)
    {
        bool show = title != null && (elapsed >= DialogDelay || cancelling);
        if (!show && !refreshing) return page;
        columns = Math.Clamp(columns, 1, 400);
        var screen = (string[])page.Clone();
        string accent = Accent(color);
        char spinner = "⠋⠙⠹⠸⠼⠴⠦⠧⠇⠏"[(int)(now / 100 % 10)];
        if (!show)
        {
            // Use the status line’s left margin so notices and errors keep their priority.
            if (screen.Length > 1 && screen[^2].StartsWith("  ", StringComparison.Ordinal))
                screen[^2] = accent + spinner + Reset + screen[^2][1..];
            return screen;
        }

        if (cancelling) progress = new("Cancelling…", "Checking pending work");
        if (screen.Length < 10 || columns < 36)
            return [Crop($"{spinner} {progress?.Stage ?? title}" + (cancelling ? "" : "  [Esc] Cancel"), columns - 1)];

        int width = Math.Min(56, columns - 8);
        string pad = new(' ', (columns - width - 4) / 2);
        string rule = new('─', width + 2);
        int row = (screen.Length - (progress == null ? 5 : 8)) / 2;
        void Line(string text, string style = "")
        {
            string value = Crop(text, width);
            int remaining = Math.Max(0, width - AnsiText.GetVisibleWidth(value, 4));
            screen[row++] = pad + "│ " + style + value + Reset + new string(' ', remaining) + " │";
        }

        screen[row++] = pad + "┌" + rule + "┐";
        Line(progress == null ? $"{spinner}  {title}" : title!, Bold + accent);
        Line("");
        if (progress != null)
        {
            Line($"{spinner}  {progress.Stage}", accent);
            Line(progress.Detail is { } detail ? "   " + detail : "");
        }
        if (progress is { Total: > 0 } p)
        {
            string counts = $"  {p.Completed}/{p.Total}  {Math.Round(100.0 * p.Completed / p.Total)}%";
            int length = Math.Max(0, width - counts.Length);
            int filled = (int)((long)length * p.Completed / p.Total);
            Line(new string('█', filled) + new string('░', length - filled) + counts, accent);
        }
        else if (progress != null) Line("");
        string time = elapsed >= 1000 ? $"Elapsed {elapsed / 1000}s" : "";
        Line(time + (cancelling ? "" : "[Esc] Cancel".PadLeft(width - time.Length)), Dim);
        screen[row] = pad + "└" + rule + "┘";
        screen[^2] = screen[^1] = "";
        return screen;
    }
}
