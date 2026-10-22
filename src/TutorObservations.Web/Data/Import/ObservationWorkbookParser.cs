using System.Globalization;
using System.Text.RegularExpressions;
using ClosedXML.Excel;

namespace TutorObservations.Web.Data.Import;

// Reads the ASC workbook. Columns are found by their header text, not by position, so the
// parser keeps working if staff insert or move columns. Formula columns ("New Tutor?",
// "Observ Count", "Latest Observ") are ignored: the database recomputes those.
//
// Tabs it understands:
//   Tracking            one row per tutor: name, USER, Status, Observ 1, Observ 2, Staff Notes
//                       plus the PA list (First / Last / Initials) to the right
//   scheduling tabs     every visible tab whose header row has "Observing PA" and "Tutor Name"
//                       (one per month, e.g. "Aug 30 to Sept 30"); TEMPLATE / example tabs are skipped
public static partial class ObservationWorkbookParser
{
    private const string TrackingSheet = "Tracking";
    private static readonly CultureInfo UsCulture = CultureInfo.GetCultureInfo("en-US");

    public static ParsedWorkbook Parse(string path)
    {
        using var stream = File.OpenRead(path);
        return Parse(stream);
    }

    public static ParsedWorkbook Parse(Stream xlsx)
    {
        using var workbook = new XLWorkbook(xlsx);
        var result = new ParsedWorkbook();

        if (!workbook.TryGetWorksheet(TrackingSheet, out var tracking))
        {
            result.Report.Error("workbook", $"No '{TrackingSheet}' tab found.");
        }
        else
        {
            ReadTracking(tracking, result);
            ReadProgramAssistantList(tracking, result);
        }

        foreach (var sheet in workbook.Worksheets)
        {
            if (sheet.Name.Equals(TrackingSheet, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var header = FindHeaderRow(sheet, "observing pa", "tutor name");
            if (header is null)
            {
                continue;
            }

            if (sheet.Visibility != XLWorksheetVisibility.Visible || IsTemplateOrExample(sheet.Name))
            {
                result.Report.Info(sheet.Name, "Skipped (hidden, template or example tab).");
                continue;
            }

            result.ScheduleSheets.Add(sheet.Name);
            ReadSchedule(sheet, header.Value.Row, header.Value.Columns, result);
            ReadProgramAssistantList(sheet, result);
        }

        if (result.ScheduleSheets.Count == 0)
        {
            result.Report.Warn("workbook", "No scheduling tabs found (looked for a header row with 'Observing PA' and 'Tutor Name').");
        }

        return result;
    }

    private static void ReadTracking(IXLWorksheet sheet, ParsedWorkbook result)
    {
        var header = FindHeaderRow(sheet, "last name, first name", "user");
        if (header is null)
        {
            result.Report.Error(sheet.Name, "Header row with 'Last Name, First Name' and 'USER' not found.");
            return;
        }

        var (headerRow, cols) = header.Value;
        int? Col(string name) => cols.TryGetValue(name, out var c) ? c : null;
        var nameCol = cols["last name, first name"];
        var userCol = cols["user"];
        var numberCol = Col("#");
        var statusCol = Col("status");
        var obs1Col = Col("observ 1");
        var obs2Col = Col("observ 2");
        var notesCol = Col("staff notes");

        var lastRow = sheet.LastRowUsed()?.RowNumber() ?? headerRow;
        for (var r = headerRow + 1; r <= lastRow; r++)
        {
            var row = sheet.Row(r);
            var where = $"{sheet.Name}!{r}";
            var name = Text(row.Cell(nameCol));
            if (name is null)
            {
                continue;
            }

            // Row 2 is the sheet's own example ("_Last Name, First Name", # = 0).
            if (name.StartsWith('_') || (numberCol is int n && Text(row.Cell(n)) == "0"))
            {
                continue;
            }

            var username = Text(row.Cell(userCol));
            if (username is null)
            {
                result.Report.Error(where, $"Tutor '{name}' has no USER (username); row skipped.");
                continue;
            }

            result.Tutors.Add(new ParsedTutor(
                r,
                name,
                username.ToLowerInvariant(),
                statusCol is int s ? Text(row.Cell(s)) : null,
                obs1Col is int o1 ? Date(row.Cell(o1), where, result.Report) : null,
                obs2Col is int o2 ? Date(row.Cell(o2), where, result.Report) : null,
                notesCol is int nc ? Text(row.Cell(nc)) : null));
        }
    }

    private static void ReadSchedule(IXLWorksheet sheet, int headerRow, Dictionary<string, int> cols, ParsedWorkbook result)
    {
        int? Col(string name) => cols.TryGetValue(name, out var c) ? c : null;
        var paCol = cols["observing pa"];
        var tutorCol = cols["tutor name"];
        var dateCol = Col("appt date");
        var timeCol = Col("time");
        var meetingCol = Col("meeting type");
        var apptCol = Col("appt type");
        var locationCol = Col("location");
        var happenedCol = Col("did observ happen");

        var lastRow = sheet.LastRowUsed()?.RowNumber() ?? headerRow;
        for (var r = headerRow + 1; r <= lastRow; r++)
        {
            var row = sheet.Row(r);
            var where = $"{sheet.Name}!{r}";
            var tutor = Text(row.Cell(tutorCol));
            var pa = Text(row.Cell(paCol));
            var date = dateCol is int d ? Date(row.Cell(d), where, result.Report) : null;

            if (tutor is null)
            {
                if (pa is not null || date is not null)
                {
                    result.Report.Warn(where, "Row has a PA or date but no tutor name; skipped.");
                }
                continue;
            }

            if (date is null)
            {
                result.Report.Warn(where, $"No appointment date for '{tutor}'.");
            }

            var meetingText = meetingCol is int m ? Text(row.Cell(m)) : null;
            var apptText = apptCol is int a ? Text(row.Cell(a)) : null;
            var happenedText = happenedCol is int h ? Text(row.Cell(h)) : null;

            var attempt = new ParsedAttempt(
                sheet.Name,
                r,
                pa?.ToUpperInvariant(),
                tutor,
                date,
                timeCol is int t ? Time(row.Cell(t), where, result.Report) : null,
                ParseMeetingType(meetingText, where, result.Report),
                ParseAppointmentType(apptText, where, result.Report),
                locationCol is int l ? Text(row.Cell(l)) : null,
                ParseYesNo(happenedText, where, result.Report));

            if (attempt.ObserverInitials is null || attempt.Location is null || attempt.MeetingType is null)
            {
                result.Report.Warn(where, $"Incomplete row for '{tutor}' (missing PA, location or meeting type).");
            }

            result.Attempts.Add(attempt);
        }
    }

    // Finds a "First | Last | Initials" block anywhere in the first rows and reads it downward.
    private static void ReadProgramAssistantList(IXLWorksheet sheet, ParsedWorkbook result)
    {
        var initialsCell = sheet.Range(1, 1, 8, Math.Max(1, sheet.LastColumnUsed()?.ColumnNumber() ?? 1))
            .CellsUsed()
            .FirstOrDefault(c => Normalize(Text(c)) == "initials"
                && c.Address.ColumnNumber >= 3
                && Normalize(Text(c.CellLeft())) == "last"
                && Normalize(Text(c.CellLeft().CellLeft())) == "first");
        if (initialsCell is null)
        {
            return;
        }

        var col = initialsCell.Address.ColumnNumber;
        var lastRow = sheet.LastRowUsed()?.RowNumber() ?? initialsCell.Address.RowNumber;
        for (var r = initialsCell.Address.RowNumber + 1; r <= lastRow; r++)
        {
            var initials = Text(sheet.Cell(r, col))?.ToUpperInvariant();
            var first = Text(sheet.Cell(r, col - 2));
            var last = Text(sheet.Cell(r, col - 1));
            if (initials is null)
            {
                if (first is null && last is null)
                {
                    break;
                }
                continue;
            }
            result.ProgramAssistants.Add(new ParsedProgramAssistant(initials, first ?? "", last ?? "", $"{sheet.Name}!{r}"));
        }
    }

    // Looks in the first rows for one row that contains every required header.
    private static (int Row, Dictionary<string, int> Columns)? FindHeaderRow(IXLWorksheet sheet, params string[] required)
    {
        var lastCol = sheet.LastColumnUsed()?.ColumnNumber() ?? 0;
        for (var r = 1; r <= 6; r++)
        {
            var cols = new Dictionary<string, int>();
            for (var c = 1; c <= lastCol; c++)
            {
                var key = Normalize(Text(sheet.Cell(r, c)));
                if (key is not null)
                {
                    cols.TryAdd(key, c);
                }
            }

            if (required.All(cols.ContainsKey))
            {
                return (r, cols);
            }
        }
        return null;
    }

    private static bool IsTemplateOrExample(string name) =>
        name.Contains("template", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("ex_", StringComparison.OrdinalIgnoreCase)
        || name.Contains("example", StringComparison.OrdinalIgnoreCase);

    // Header key: lower case, single spaces, no trailing "?" or ":".
    private static string? Normalize(string? text) =>
        text is null ? null : Spaces().Replace(text.Trim().TrimEnd('?', ':').Trim(), " ").ToLowerInvariant();

    // Trimmed cell text with runs of whitespace collapsed; null when blank.
    private static string? Text(IXLCell cell)
    {
        if (cell.Value.IsBlank || cell.Value.IsError)
        {
            return null;
        }
        var raw = cell.Value.IsText ? cell.Value.GetText() : cell.GetFormattedString();
        var text = Spaces().Replace(raw, " ").Trim();
        return text.Length == 0 ? null : text;
    }

    private static DateTime? Date(IXLCell cell, string where, ImportReport report)
    {
        var v = cell.Value;
        if (v.IsBlank)
        {
            return null;
        }
        if (v.IsDateTime)
        {
            return v.GetDateTime().Date;
        }
        if (v.IsNumber)
        {
            return DateTime.FromOADate(v.GetNumber()).Date;
        }
        var text = Text(cell);
        if (text is null)
        {
            return null;
        }
        if (DateTime.TryParse(text, UsCulture, DateTimeStyles.AllowWhiteSpaces, out var parsed))
        {
            return parsed.Date;
        }
        report.Warn($"{where} ({cell.Address.ColumnLetter})", $"Could not read '{text}' as a date; left empty.");
        return null;
    }

    private static TimeSpan? Time(IXLCell cell, string where, ImportReport report)
    {
        var v = cell.Value;
        if (v.IsBlank)
        {
            return null;
        }
        if (v.IsTimeSpan)
        {
            return v.GetTimeSpan();
        }
        if (v.IsDateTime)
        {
            return v.GetDateTime().TimeOfDay;
        }
        if (v.IsNumber)
        {
            return TimeSpan.FromDays(v.GetNumber() % 1);
        }
        var text = Text(cell);
        if (text is not null && DateTime.TryParse(text, UsCulture, DateTimeStyles.NoCurrentDateDefault, out var parsed))
        {
            return parsed.TimeOfDay;
        }
        report.Warn($"{where} ({cell.Address.ColumnLetter})", $"Could not read '{text}' as a time; left empty.");
        return null;
    }

    private static MeetingType? ParseMeetingType(string? text, string where, ImportReport report)
    {
        switch (Letters(text))
        {
            case null: return null;
            case "inperson": return MeetingType.InPerson;
            case "virtual" or "online" or "zoom": return MeetingType.Virtual;
            default:
                report.Warn(where, $"Unknown meeting type '{text}'; left empty.");
                return null;
        }
    }

    private static AppointmentType? ParseAppointmentType(string? text, string where, ImportReport report)
    {
        switch (Letters(text))
        {
            case null: return null;
            case "scheduled": return AppointmentType.Scheduled;
            case "dropin" or "walkin": return AppointmentType.DropIn;
            default:
                report.Warn(where, $"Unknown appointment type '{text}'; left empty.");
                return null;
        }
    }

    private static bool? ParseYesNo(string? text, string where, ImportReport report)
    {
        switch (Letters(text))
        {
            case null: return null;
            case "yes" or "y": return true;
            case "no" or "n": return false;
            default:
                report.Warn(where, $"Unknown value '{text}' in 'Did Observ happen?'; treated as no outcome yet.");
                return null;
        }
    }

    // "In-Person" -> "inperson", "Drop-in" -> "dropin".
    private static string? Letters(string? text)
    {
        if (text is null)
        {
            return null;
        }
        var letters = new string(text.Where(char.IsLetter).ToArray()).ToLowerInvariant();
        return letters.Length == 0 ? null : letters;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
