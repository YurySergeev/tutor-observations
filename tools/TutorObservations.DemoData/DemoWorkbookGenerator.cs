using ClosedXML.Excel;

namespace TutorObservations.DemoData;

// Writes a fake ASC "Observation Tracking & Scheduling" workbook, laid out exactly the way
// ObservationWorkbookParser reads the real one:
//   Tracking            headers in row 1, the sheet's own example in row 2, PA list (First/Last/Initials) in I:K
//   monthly tabs        title in row 1, headers in row 2, PA list to the right starting in M4
public static class DemoWorkbookGenerator
{
    private const string DateFormat = "m/d/yyyy";
    private const string TimeFormat = "h:mm AM/PM";

    private static readonly string[] TrackingHeaders = ["#", "Last Name, First Name", "USER", "Status", "Observ 1", "Observ 2", "Staff Notes"];
    private static readonly string[] ScheduleHeaders =
    [
        "Observing PA", "Tutor Name", "Appt Date", "Time", "Meeting Type", "Appt Type", "Location",
        "Did Observ happen?", "New Tutor?", "Observ Count", "Latest Observ",
    ];

    public static MemoryStream Create(DemoOptions options) => Write(DemoRoster.Create(options));

    public static MemoryStream Write(DemoRoster roster)
    {
        using var wb = new XLWorkbook();

        // Fixed, so the same options give the same file properties.
        wb.Properties.Created = roster.Options.SemesterStart.Date;
        wb.Properties.Modified = roster.Options.SemesterStart.Date;
        wb.Properties.Author = "TutorObservations.DemoData";

        WriteTracking(wb.AddWorksheet("Tracking"), roster);
        foreach (var tab in ScheduleTabs(roster))
        {
            WriteSchedule(wb.AddWorksheet(tab.Name), tab, roster);
        }

        var stream = new MemoryStream();
        wb.SaveAs(stream);
        stream.Position = 0;
        return stream;
    }

    private static void WriteTracking(IXLWorksheet t, DemoRoster roster)
    {
        for (var i = 0; i < TrackingHeaders.Length; i++)
        {
            t.Cell(1, i + 1).Value = TrackingHeaders[i];
        }
        t.Row(1).Style.Font.Bold = true;

        // The real sheet keeps an example in row 2 (# = 0, name starting with "_"); the parser skips it.
        t.Cell(2, 1).Value = 0;
        t.Cell(2, 2).Value = "_Last Name, First Name";
        t.Cell(2, 3).Value = "_username";

        // Tutors and PAs together, in name order like the real roster. PAs have Status "PA" and no observations.
        var people = roster.Tutors
            .Select(x => (x.LastName, x.FirstName, x.Name, x.User, Status: x.IsNew ? "New" : null, x.Observation1, x.Observation2, x.Notes))
            .Concat(roster.ProgramAssistants
                .Select(p => (p.LastName, p.FirstName, p.Name, p.User, Status: (string?)"PA", Observation1: (DateTime?)null, Observation2: (DateTime?)null, Notes: (string?)null)))
            .OrderBy(p => p.LastName, StringComparer.Ordinal).ThenBy(p => p.FirstName, StringComparer.Ordinal)
            .ToList();

        for (var i = 0; i < people.Count; i++)
        {
            var row = i + 3;
            var p = people[i];
            t.Cell(row, 1).Value = i + 1;
            t.Cell(row, 2).Value = p.Name;
            t.Cell(row, 3).Value = p.User;
            if (p.Status is not null) t.Cell(row, 4).Value = p.Status;
            if (p.Observation1 is { } o1) t.Cell(row, 5).Value = o1;
            if (p.Observation2 is { } o2) t.Cell(row, 6).Value = o2;
            if (p.Notes is not null) t.Cell(row, 7).Value = p.Notes;
        }
        t.Range(3, 5, people.Count + 2, 6).Style.NumberFormat.Format = DateFormat;

        t.Cell("I1").Value = "PA List";
        WriteProgramAssistantList(t, headerRow: 2, firstColumn: 9, roster);

        SetWidths(t, [5, 26, 14, 8, 11, 11, 30, 3, 12, 12, 9]);
    }

    private static void WriteSchedule(IXLWorksheet s, ScheduleTab tab, DemoRoster roster)
    {
        s.Cell("B1").Value = $"Observation Scheduling - {tab.First:MMMM d} to {tab.Last:MMMM d}";
        s.Cell("B1").Style.Font.Bold = true;
        s.Cell("I1").Value = "Do not edit these columns!";
        for (var i = 0; i < ScheduleHeaders.Length; i++)
        {
            s.Cell(2, i + 1).Value = ScheduleHeaders[i];
        }
        s.Row(2).Style.Font.Bold = true;

        var row = 3;
        foreach (var a in tab.Attempts)
        {
            s.Cell(row, 1).Value = a.ObserverInitials;
            s.Cell(row, 2).Value = a.Tutor.Name;
            s.Cell(row, 3).Value = a.StartsAt.Date;
            s.Cell(row, 4).Value = a.StartsAt.TimeOfDay;
            s.Cell(row, 5).Value = a.IsVirtual ? "Virtual" : "In-Person";
            s.Cell(row, 6).Value = a.DropIn ? "Drop-in" : "Scheduled";
            s.Cell(row, 7).Value = a.Location;
            if (a.Happened is { } happened)
            {
                s.Cell(row, 8).Value = happened ? "Yes" : "No";
            }
            row++;
        }
        if (row > 3)
        {
            s.Range(3, 3, row - 1, 3).Style.NumberFormat.Format = DateFormat;
            s.Range(3, 4, row - 1, 4).Style.NumberFormat.Format = TimeFormat;
        }

        s.Cell("M3").Value = "PA List";
        WriteProgramAssistantList(s, headerRow: 4, firstColumn: 13, roster);

        SetWidths(s, [12, 26, 11, 10, 12, 11, 18, 18, 11, 12, 12, 3, 12, 12, 9]);
    }

    private static void WriteProgramAssistantList(IXLWorksheet sheet, int headerRow, int firstColumn, DemoRoster roster)
    {
        sheet.Cell(headerRow, firstColumn).Value = "First";
        sheet.Cell(headerRow, firstColumn + 1).Value = "Last";
        sheet.Cell(headerRow, firstColumn + 2).Value = "Initials";
        sheet.Range(headerRow, firstColumn, headerRow, firstColumn + 2).Style.Font.Bold = true;

        var row = headerRow + 1;
        foreach (var pa in roster.ProgramAssistants.OrderBy(p => p.LastName, StringComparer.Ordinal).ThenBy(p => p.FirstName, StringComparer.Ordinal))
        {
            sheet.Cell(row, firstColumn).Value = pa.FirstName;
            sheet.Cell(row, firstColumn + 1).Value = pa.LastName;
            sheet.Cell(row, firstColumn + 2).Value = pa.Initials;
            row++;
        }
    }

    private static void SetWidths(IXLWorksheet sheet, double[] widths)
    {
        for (var i = 0; i < widths.Length; i++)
        {
            sheet.Column(i + 1).Width = widths[i];
        }
    }

    private sealed record ScheduleTab(string Name, DateTime First, DateTime Last, List<DemoAttempt> Attempts);

    // One tab per month, like the real workbook ("Oct 1 to Oct 31"). A semester that starts late in a
    // month folds those days into the next tab ("Aug 24 to Sept 30"). Months after the last row are left out.
    private static List<ScheduleTab> ScheduleTabs(DemoRoster roster)
    {
        var start = roster.Options.SemesterStart.Date;
        var end = roster.Options.SemesterEnd.Date;
        var lastNeeded = roster.Attempts.Count > 0 ? roster.Attempts.Max(a => a.StartsAt.Date) : start;

        var tabs = new List<ScheduleTab>();
        var first = start;
        while (first <= end && first <= lastNeeded)
        {
            var monthEnd = new DateTime(first.Year, first.Month, 1).AddMonths(1).AddDays(-1);
            if (first.Day > 15 && monthEnd < end)
            {
                monthEnd = monthEnd.AddDays(1).AddMonths(1).AddDays(-1);
            }
            var last = monthEnd < end ? monthEnd : end;
            var rows = roster.Attempts.Where(a => a.StartsAt.Date >= first && a.StartsAt.Date <= last).ToList();
            tabs.Add(new ScheduleTab($"{Month(first)} {first.Day} to {Month(last)} {last.Day}", first, last, rows));
            first = last.AddDays(1);
        }
        return tabs;
    }

    // The ASC workbook writes September as "Sept".
    private static string Month(DateTime d) => d.Month == 9 ? "Sept" : d.ToString("MMM", System.Globalization.CultureInfo.InvariantCulture);
}
