using System.Text;

namespace G3MStudio.Core.Workspace;

/// <summary>A result list (Find Usages, Find Unreferenced Assets, Find Dead Resources) as a CSV file or a Markdown table.</summary>
public static class ResultExport
{
    /// <summary>True when the file name asks for Markdown (.md or .markdown); every other name gets CSV.</summary>
    public static bool IsMarkdown(string path) => Path.GetExtension(path).ToUpperInvariant() is ".MD" or ".MARKDOWN";

    /// <summary>The list in the form the file name asks for: a Markdown table under the title, or CSV (where the title is left out).</summary>
    public static string For(string path, string title, IReadOnlyList<string> header, IEnumerable<IReadOnlyList<string>> rows) =>
        IsMarkdown(path) ? ToMarkdown(title, header, rows) : ToCsv(header, rows);

    /// <summary>
    /// The header and rows as CSV: a field with a comma, a quote or a line break goes in quotes, with each quote doubled. A field that a spreadsheet would run
    /// as a formula (it starts with =, +, -, @, a tab or a carriage return and is not a number) gets a ' in front.
    /// </summary>
    public static string ToCsv(IReadOnlyList<string> header, IEnumerable<IReadOnlyList<string>> rows)
    {
        var csv = new StringBuilder();
        foreach (var row in rows.Prepend(header)) csv.AppendJoin(',', row.Select(CsvField)).Append("\r\n");
        return csv.ToString();
    }

    private static string CsvField(string field)
    {
        // Names and code lines come from the game file, so a cell such as =HYPERLINK(...) must stay text.
        if (field.Length > 0 && field[0] is '=' or '+' or '-' or '@' or '\t' or '\r' && !double.TryParse(field, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)) field = "'" + field;
        return field.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + field.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : field;
    }

    /// <summary>The title and a Markdown table of the rows: a pipe in a cell is escaped and a line break becomes &lt;br&gt;, so each row stays one line.</summary>
    public static string ToMarkdown(string title, IReadOnlyList<string> header, IEnumerable<IReadOnlyList<string>> rows)
    {
        var md = new StringBuilder();
        if (title.Length > 0) md.Append(MarkdownCell(title)).Append("\n\n");
        Line(header);
        md.Append('|').Append(string.Concat(Enumerable.Repeat(" --- |", header.Count))).Append('\n');
        foreach (var row in rows) Line(row);
        return md.ToString();

        void Line(IReadOnlyList<string> cells) => md.Append("| ").AppendJoin(" | ", cells.Select(MarkdownCell)).Append(" |\n");
    }

    private static string MarkdownCell(string cell) =>
        cell.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("|", "\\|", StringComparison.Ordinal).Replace("\r\n", "<br>", StringComparison.Ordinal).Replace("\n", "<br>", StringComparison.Ordinal).Replace("\r", "<br>", StringComparison.Ordinal);
}
