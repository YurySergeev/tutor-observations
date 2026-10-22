using ClosedXML.Excel;

namespace TutorObservations.Tests.Import;

// Builds a small workbook laid out like the ASC "Observation Tracking & Scheduling" file, with fake people only.
internal static class TestWorkbook
{
    public static MemoryStream Create(Action<XLWorkbook>? customize = null)
    {
        using var wb = new XLWorkbook();

        // Monthly scheduling tab: title in row 1, headers in row 2, PA list off to the right.
        var s = wb.AddWorksheet("Aug 30 to Sept 30");
        s.Cell("B1").Value = "Observation Scheduling - August 24th to September 30th";
        s.Cell("I1").Value = "Do not edit these columns!";
        string[] headers = ["Observing PA", "Tutor Name", "Appt Date", "Time", "Meeting Type", "Appt Type", "Location", "Did Observ happen?", "New Tutor?", "Observ Count", "Latest Observ"];
        for (var i = 0; i < headers.Length; i++)
        {
            s.Cell(2, i + 1).Value = headers[i];
        }
        Schedule(s, 3, "AA", "Tester, Ann", new DateTime(2026, 8, 31), new TimeSpan(14, 0, 0), "In-Person", "Scheduled", "CUE 112", "Yes");
        Schedule(s, 4, "BB ", "Sample,  Ben", new DateTime(2026, 9, 1), new TimeSpan(12, 30, 0), "In-Person", "Drop-in", "Library 2nd Floor", "No");
        Schedule(s, 5, "AA", "Sample, Ben", new DateTime(2026, 9, 8), new TimeSpan(9, 0, 0), "Virtual", "Scheduled", "Library 2nd Floor", null);
        Schedule(s, 6, "AA", "Tester, Ann", new DateTime(2026, 9, 15), new TimeSpan(16, 0, 0), "In-Person", "Scheduled", "CUE 112", "Yes");
        Schedule(s, 7, "ZZ", "Demo, Cal", new DateTime(2026, 9, 16), new TimeSpan(10, 0, 0), "In-Person", "Scheduled", "CUE 112", "No");
        s.Cell("M3").Value = "PA List";
        s.Cell("M4").Value = "First"; s.Cell("N4").Value = "Last"; s.Cell("O4").Value = "Initials"; s.Cell("P4").Value = "Planned Obs";
        s.Cell("M5").Value = "Alex"; s.Cell("N5").Value = "Able"; s.Cell("O5").Value = "AA";
        s.Cell("M6").Value = "Bo"; s.Cell("N6").Value = "Baker"; s.Cell("O6").Value = "BB";

        // Tracking tab: headers in row 1, the sheet's own example in row 2, PA list in I:K.
        var t = wb.AddWorksheet("Tracking");
        string[] trackingHeaders = ["#", "Last Name, First Name", "USER", "Status", "Observ 1", "Observ 2", "Staff Notes"];
        for (var i = 0; i < trackingHeaders.Length; i++)
        {
            t.Cell(1, i + 1).Value = trackingHeaders[i];
        }
        t.Cell("I1").Value = "New Tutors";
        Tracking(t, 2, 0, "_Last Name, First Name", "_aflash", null, new DateTime(2024, 1, 27), null, "_notes");
        Tracking(t, 3, 1, "Tester, Ann", "atester", "New", new DateTime(2026, 8, 31), null, null);
        Tracking(t, 4, 2, "Sample, Ben", "BSAMPLE2", null, new DateTime(2026, 9, 1), null, "Session was short");
        Tracking(t, 5, 3, "Demo, Cal", "cdemo", "PA", null, null, null);
        Tracking(t, 6, 4, "Extra, Dee", "dextra", null, new DateTime(2026, 9, 2), null, null);
        t.Cell("I2").Value = "First"; t.Cell("J2").Value = "Last"; t.Cell("K2").Value = "Initials";
        t.Cell("I3").Value = "Alex"; t.Cell("J3").Value = "Able"; t.Cell("K3").Value = "AA";
        t.Cell("I4").Value = "Bo"; t.Cell("J4").Value = "Baker"; t.Cell("K4").Value = "BB";
        t.Cell("I5").Value = "Cy"; t.Cell("J5").Value = "Cole"; t.Cell("K5").Value = "CC";

        // Template and hidden example tabs have the same headers but must be ignored.
        var template = wb.AddWorksheet("TEMPLATE");
        for (var i = 0; i < headers.Length; i++)
        {
            template.Cell(2, i + 1).Value = headers[i];
        }
        Schedule(template, 3, "AA", "Tester, Ann", new DateTime(2026, 9, 3), new TimeSpan(9, 0, 0), "In-Person", "Scheduled", "CUE 112", "Yes");
        var example = wb.AddWorksheet("Spring example");
        for (var i = 0; i < headers.Length; i++)
        {
            example.Cell(2, i + 1).Value = headers[i];
        }
        Schedule(example, 3, "AA", "Nobody, Here", new DateTime(2026, 3, 3), new TimeSpan(9, 0, 0), "In-Person", "Scheduled", "CUE 112", "Yes");
        var hidden = wb.AddWorksheet("Old tab");
        for (var i = 0; i < headers.Length; i++)
        {
            hidden.Cell(2, i + 1).Value = headers[i];
        }
        Schedule(hidden, 3, "AA", "Nobody, Here", new DateTime(2026, 3, 3), new TimeSpan(9, 0, 0), "In-Person", "Scheduled", "CUE 112", "Yes");
        hidden.Hide();

        customize?.Invoke(wb);

        var stream = new MemoryStream();
        wb.SaveAs(stream);
        stream.Position = 0;
        return stream;
    }

    private static void Schedule(IXLWorksheet s, int row, string pa, string tutor, DateTime date, TimeSpan time,
        string meeting, string appt, string location, string? happened)
    {
        s.Cell(row, 1).Value = pa;
        s.Cell(row, 2).Value = tutor;
        s.Cell(row, 3).Value = date;
        s.Cell(row, 4).Value = time;
        s.Cell(row, 5).Value = meeting;
        s.Cell(row, 6).Value = appt;
        s.Cell(row, 7).Value = location;
        if (happened is not null)
        {
            s.Cell(row, 8).Value = happened;
        }
        s.Cell(row, 9).FormulaA1 = "=IF(B3=\"\",\"\",\"New\")"; // formula columns are ignored
    }

    private static void Tracking(IXLWorksheet t, int row, int number, string name, string user, string? status,
        DateTime? obs1, DateTime? obs2, string? notes)
    {
        t.Cell(row, 1).Value = number;
        t.Cell(row, 2).Value = name;
        t.Cell(row, 3).Value = user;
        if (status is not null) t.Cell(row, 4).Value = status;
        if (obs1 is not null) t.Cell(row, 5).Value = obs1.Value;
        if (obs2 is not null) t.Cell(row, 6).Value = obs2.Value;
        if (notes is not null) t.Cell(row, 7).Value = notes;
    }
}
