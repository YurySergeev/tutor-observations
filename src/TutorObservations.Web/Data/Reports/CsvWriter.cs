using System.Text;

namespace TutorObservations.Web.Data.Reports;

// Builds a CSV file as bytes. Excel is where these files end up, so the output carries a UTF-8
// byte order mark and defuses values Excel would otherwise run as formulas.
public static class CsvWriter
{
    public static byte[] Build(IEnumerable<string[]> rows)
    {
        var text = new StringBuilder();

        foreach (var row in rows)
        {
            text.AppendJoin(',', row.Select(Field));
            text.Append("\r\n");
        }

        // Without the mark Excel reads the file in the system codepage and mangles any accent.
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    private static string Field(string? value)
    {
        var text = value ?? "";
        if (text.Length == 0)
        {
            return "";
        }

        // A leading = + - or @ makes Excel treat the cell as a formula, and so can a tab or carriage
        // return in front of one (OWASP's CSV injection list). Staff notes are free text typed by
        // PAs, so prefix an apostrophe, which Excel strips on display.
        if (text[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            text = "'" + text;
        }

        var mustQuote = text.Contains(',')
                        || text.Contains('"')
                        || text.Contains('\n')
                        || text.Contains('\r')
                        || text[0] == '\''
                        || text != text.Trim();

        return mustQuote ? '"' + text.Replace("\"", "\"\"") + '"' : text;
    }
}
