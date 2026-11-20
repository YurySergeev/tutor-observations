using System.Text;

namespace TutorObservations.Web.Data;

// Small CSV reader: quoted fields, delimiters and doubled quotes inside quotes, Windows line endings.
// Tab-separated text (a paste from Excel) reads the same way with delimiter '\t'.
public static class CsvText
{
    public static List<string[]> Parse(TextReader reader, char delimiter = ',')
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        int ch;
        while ((ch = reader.Read()) != -1)
        {
            var c = (char)ch;
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (reader.Peek() == '"') { sb.Append('"'); reader.Read(); }
                    else inQuotes = false;
                }
                else sb.Append(c);
            }
            else if (c == '"') inQuotes = true;
            else if (c == delimiter) { row.Add(sb.ToString()); sb.Clear(); }
            else if (c == '\r') { }
            else if (c == '\n')
            {
                row.Add(sb.ToString()); sb.Clear();
                rows.Add(row.ToArray()); row.Clear();
            }
            else sb.Append(c);
        }
        if (sb.Length > 0 || row.Count > 0)
        {
            row.Add(sb.ToString());
            rows.Add(row.ToArray());
        }
        return rows;
    }
}
