namespace Dongnipp.CLI;

/// <summary>
/// 控制台输出工具：颜色、对齐表格、中英文混排宽度计算。
/// </summary>
internal static class Ui
{
    public static bool ColorEnabled { get; set; } = true;

    public static void Info(string message) => Write(ConsoleColor.DarkCyan, "· ", message);

    public static void Success(string message) => Write(ConsoleColor.Green, "√ ", message);

    public static void Warn(string message) => Write(ConsoleColor.Yellow, "! ", message);

    public static void Detail(string message)
    {
        if (ColorEnabled) Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine("  " + message);
        if (ColorEnabled) Console.ResetColor();
    }

    public static void Debug(string message)
    {
        if (ColorEnabled) Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine("  [debug] " + message);
        if (ColorEnabled) Console.ResetColor();
    }

    public static void Error(string message)
    {
        if (ColorEnabled)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.Error.Write("× ");
            Console.ResetColor();
        }
        else
        {
            Console.Error.Write("× ");
        }

        Console.Error.WriteLine(message);
    }

    public static void Prompt(string label)
    {
        if (ColorEnabled) Console.ForegroundColor = ConsoleColor.Cyan;
        Console.Write(label + "：");
        if (ColorEnabled) Console.ResetColor();
    }

    private static void Write(ConsoleColor color, string prefix, string message)
    {
        if (ColorEnabled)
        {
            Console.ForegroundColor = color;
            Console.Write(prefix);
            Console.ResetColor();
        }
        else
        {
            Console.Write(prefix);
        }

        Console.WriteLine(message);
    }

    /// <summary>
    /// 按显示宽度输出表格。中文、全角字符按 2 列计算，保证在等宽字体下对齐。
    /// </summary>
    public static void Table(string[] headers, IReadOnlyList<string[]> rows, bool[] rightAlign)
    {
        int columns = headers.Length;
        int[] widths = new int[columns];

        for (int c = 0; c < columns; c++)
        {
            widths[c] = DisplayWidth(headers[c]);
        }

        foreach (string[] row in rows)
        {
            for (int c = 0; c < columns && c < row.Length; c++)
            {
                widths[c] = Math.Max(widths[c], DisplayWidth(row[c]));
            }
        }

        Console.WriteLine(FormatRow(headers));
        Console.WriteLine(string.Join("  ", widths.Select(w => new string('─', w))));

        foreach (string[] row in rows)
        {
            Console.WriteLine(FormatRow(row));
        }

        string FormatRow(string[] cells)
        {
            List<string> parts = new(columns);

            for (int c = 0; c < columns; c++)
            {
                string cell = c < cells.Length ? cells[c] ?? string.Empty : string.Empty;
                int padding = Math.Max(0, widths[c] - DisplayWidth(cell));

                parts.Add(rightAlign[c] && c < rightAlign.Length
                    ? new string(' ', padding) + cell
                    : cell + new string(' ', padding));
            }

            return string.Join("  ", parts).TrimEnd();
        }
    }

    public static int DisplayWidth(string text)
    {
        int width = 0;

        foreach (char ch in text)
        {
            if (char.IsControl(ch)) continue;
            width += IsWide(ch) ? 2 : 1;
        }

        return width;
    }

    private static bool IsWide(char ch)
    {
        return ch >= 0x1100 && (
            ch <= 0x115F ||
            ch is '\u2329' or '\u232A' ||
            (ch >= 0x2E80 && ch <= 0xA4CF && ch != '\u303F') ||
            (ch >= 0xAC00 && ch <= 0xD7A3) ||
            (ch >= 0xF900 && ch <= 0xFAFF) ||
            (ch >= 0xFE10 && ch <= 0xFE19) ||
            (ch >= 0xFE30 && ch <= 0xFE6F) ||
            (ch >= 0xFF00 && ch <= 0xFF60) ||
            (ch >= 0xFFE0 && ch <= 0xFFE6));
    }
}
