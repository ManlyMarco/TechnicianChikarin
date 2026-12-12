using System;
using System.Text;

namespace TechnicianChikarin.Utilities;

public static class TableCreator
{
    /// <summary>
    /// Create a markdown table from a 2D array of strings. The first row can be treated as a header if desired.
    /// </summary>
    public static string CreateMarkdownTable(string[,] contents, bool firstIsHeader)
    {
        var sb = new StringBuilder();
        sb.AppendLine("```");

        // ╔═══╤═══╤═══╗
        // ║ 1 │ 2 │ 3 ║
        // ╠═══╪═══╪═══╣
        // ║ 4 │ 5 │ 6 ║
        // ╟───┼───┼───╢
        // ║ 7 │ 8 │ 9 ║
        // ╚═══╧═══╧═══╝

        var colWidths = new int[contents.GetLength(0)];
        for (var column = 0; column < contents.GetLength(0); column++)
        {
            var maxLen = 0;
            for (int row = 0; row < contents.GetLength(1); row++)
                maxLen = Math.Max(maxLen, contents[column, row].Length);

            colWidths[column] = maxLen;
        }

        DrawSeparator('╔', '═', '╤', '╗');

        for (int row = 0; row < contents.GetLength(1); row++)
        {
            for (int column = 0; column < contents.GetLength(0); column++)
            {
                sb.Append(column == 0 ? '║' : '│');
                sb.Append(' ');
                sb.Append(contents[column, row].PadRight(colWidths[column]));
                sb.Append(' ');
                if (column + 1 == contents.GetLength(0))
                    sb.Append('║');
            }
            sb.AppendLine();

            if (firstIsHeader && row == 0)
                DrawSeparator('╠', '═', '╪', '╣');
            else if (row + 1 == contents.GetLength(1))
                DrawSeparator('╚', '═', '╧', '╝');
            else
                DrawSeparator('╟', '─', '┼', '╢');
        }

        sb.AppendLine("```");
        return sb.ToString();

        void DrawSeparator(char left, char mid, char t, char right)
        {
            sb.Append(left);
            for (var column = 0; column < contents.GetLength(0); column++)
            {
                sb.Append(mid, colWidths[column] + 2);
                var last = column + 1 == contents.GetLength(0);
                sb.Append(last ? right : t);
            }

            sb.AppendLine();
        }
    }
}