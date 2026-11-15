using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TutorObservations.Tests.Audit;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Audit;

namespace TutorObservations.Tests.Import;

// Exercised against the real export Mackenzie supplied: example_appointments_export.csv.
// Student Name and Student Email are present in the file on purpose; nothing may read them.
public class AppointmentImportTests : IDisposable
{
    private const string RealExport =
        """
        Appointment ID,Student Name,Student Email,Tutor Username,Start Time,End Time,Course,Location
        1001,Fake Student A,fakea@example.com,stevens,11/9/2026 2:00 PM,11/9/2026 3:00 PM,CHEM 10050,CUE
        1002,Fake Student B,fakeb@example.com,csmith,11/9/2026 3:00 PM,11/9/2026 4:00 PM,MATH 11010,CUE
        1003,Fake Student C,fakec@example.com,cjonson,11/10/2026 10:30 AM,11/10/2026 11:30 AM,BSCI 10110,CUE
        1004,Fake Student D,faked@example.com,stevens,11/12/2026 1:00 PM,11/12/2026 2:00 PM,CHEM 10050,CUE
        1005,Fake Student E,fakee@example.com,nobody1,11/12/2026 2:00 PM,11/12/2026 3:00 PM,CHEM 10050,CUE
        """;

    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestDbFactory factory;
    private readonly AppointmentImporter importer;

    public AppointmentImportTests()
    {
        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        importer = new AppointmentImporter(factory, TestAudit.Log(factory, TimeProvider.System));

        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();
        db.Tutors.AddRange(
            new Tutor { TutorId = 1, LastName = "Stevens", FirstName = "Ray", User = "stevens" },
            new Tutor { TutorId = 2, LastName = "Smith", FirstName = "Cara", User = "csmith" },
            new Tutor { TutorId = 3, LastName = "Jonson", FirstName = "Cal", User = "cjonson" });
        db.SaveChanges();
    }

    public void Dispose()
    {
        connection.Dispose();
        GC.SuppressFinalize(this);
    }

    private Task<ImportPreview> PreviewAsync(string csv) => importer.AnalyzeAsync(new StringReader(csv));

    [Fact]
    public async Task Applying_an_import_records_what_it_changed()
    {
        await importer.ApplyAsync(await PreviewAsync(RealExport));

        var entry = Assert.Single(TestAudit.Entries(factory));
        Assert.Equal(AuditActions.AppointmentsImport, entry.Action);
        Assert.Equal("Imported appointments for Mon 9 Nov to Thu 12 Nov 2026: 4 added, 0 updated", entry.Summary);
        Assert.Contains("\"Added\":4", entry.Details);
    }

    [Fact]
    public async Task The_real_export_headers_are_understood()
    {
        var preview = await PreviewAsync(RealExport);

        Assert.Empty(preview.Problems);
        Assert.Equal(4, preview.Rows.Count);   // five rows, one tutor unknown
        Assert.Equal(4, preview.ToAdd);
    }

    [Fact]
    public async Task Us_dates_and_times_are_read_correctly()
    {
        var preview = await PreviewAsync(RealExport);

        var first = preview.Rows[0];
        Assert.Equal(new DateTime(2026, 11, 9, 14, 0, 0), first.StartsAt);
        Assert.Equal(new DateTime(2026, 11, 9, 15, 0, 0), first.EndsAt);

        var halfPast = preview.Rows.Single(r => r.TutorUser == "cjonson");
        Assert.Equal(new DateTime(2026, 11, 10, 10, 30, 0), halfPast.StartsAt);
    }

    [Fact]
    public async Task A_tutor_who_is_not_on_the_roster_is_reported_not_guessed()
    {
        var preview = await PreviewAsync(RealExport);

        Assert.Equal(["nobody1"], preview.UnmatchedTutors);
        Assert.DoesNotContain(preview.Rows, r => r.TutorUser == "nobody1");
    }

    [Fact]
    public async Task The_same_tutor_can_have_several_appointments()
    {
        var preview = await PreviewAsync(RealExport);

        Assert.Equal(2, preview.Rows.Count(r => r.TutorUser == "stevens"));
    }

    [Fact]
    public async Task Course_and_location_come_through()
    {
        var preview = await PreviewAsync(RealExport);

        var first = preview.Rows[0];
        Assert.Equal("CHEM 10050", first.Course);
        Assert.Equal("CUE", first.Location);
    }

    [Fact]
    public async Task Nothing_the_importer_produces_carries_a_student()
    {
        var preview = await PreviewAsync(RealExport);
        await importer.ApplyAsync(preview);

        await using var db = factory.CreateDbContext();
        var saved = await db.TutoringSessions.ToListAsync();

        Assert.Equal(4, saved.Count);
        foreach (var session in saved)
        {
            var text = string.Join('|', session.ExternalKey, session.Course, session.Location);
            Assert.DoesNotContain("Fake Student", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("@example.com", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Importing_the_same_file_twice_changes_nothing()
    {
        var first = await PreviewAsync(RealExport);
        await importer.ApplyAsync(first);

        var second = await PreviewAsync(RealExport);

        Assert.Equal(0, second.ToAdd);
        Assert.Equal(0, second.ToUpdate);
        Assert.Empty(second.MissingFromExport);
        Assert.Equal(4, second.Unchanged);
    }

    [Fact]
    public async Task A_windows_export_with_crlf_and_a_byte_order_mark_reads_the_same()
    {
        // The supplied sample has bare LF and no BOM, but a file saved by Excel on Windows has
        // both. Read through a StreamReader exactly as the upload page does.
        var windowsBytes = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true)
            .GetBytes(RealExport.Replace("\n", "\r\n") + "\r\n");

        using var stream = new MemoryStream(windowsBytes);
        using var reader = new StreamReader(stream);
        var preview = await importer.AnalyzeAsync(reader);

        Assert.Empty(preview.Problems);
        Assert.Equal(4, preview.Rows.Count);
        Assert.Equal("CHEM 10050", preview.Rows[0].Course);
        Assert.Equal(new DateTime(2026, 11, 9, 14, 0, 0), preview.Rows[0].StartsAt);
    }

    [Fact]
    public async Task A_trailing_blank_line_is_not_a_row()
    {
        var preview = await PreviewAsync(RealExport + "\n");

        Assert.Empty(preview.Problems);
        Assert.Equal(4, preview.Rows.Count);
    }

    [Fact]
    public async Task An_appointment_dropped_from_a_later_export_is_reported_not_cancelled()
    {
        await importer.ApplyAsync(await PreviewAsync(RealExport));

        // The same days, with appointment 1002 removed.
        var withoutOne = string.Join('\n', RealExport.Split('\n').Where(l => !l.StartsWith("1002,")));
        var preview = await PreviewAsync(withoutOne);

        var missing = Assert.Single(preview.MissingFromExport);
        Assert.Contains("nav:1002", missing);
        // The line is for a GA to act on, and must not leak the student.
        Assert.DoesNotContain("Fake Student", missing);

        await importer.ApplyAsync(preview);

        await using var db = factory.CreateDbContext();
        var untouched = await db.TutoringSessions.SingleAsync(s => s.ExternalKey == "nav:1002");
        Assert.Equal(SessionStatus.Scheduled, untouched.Status);
    }

    [Fact]
    public async Task A_partial_export_never_touches_the_appointment_beside_it()
    {
        await importer.ApplyAsync(await PreviewAsync(RealExport));

        // Only the 2pm appointment. The 3pm one starts exactly when this file's last row ends,
        // which the old inclusive window counted as missing and cancelled.
        const string onlyTwoPm =
            """
            Appointment ID,Student Name,Student Email,Tutor Username,Start Time,End Time,Course,Location
            1001,Fake Student A,fakea@example.com,stevens,11/9/2026 2:00 PM,11/9/2026 3:00 PM,CHEM 10050,CUE
            """;

        await importer.ApplyAsync(await PreviewAsync(onlyTwoPm));

        await using var db = factory.CreateDbContext();
        var threePm = await db.TutoringSessions.SingleAsync(s => s.ExternalKey == "nav:1002");
        Assert.Equal(SessionStatus.Scheduled, threePm.Status);
    }

    [Fact]
    public async Task An_observation_booked_on_an_appointment_survives_a_later_export()
    {
        await importer.ApplyAsync(await PreviewAsync(RealExport));

        await using (var db = factory.CreateDbContext())
        {
            var session = await db.TutoringSessions.SingleAsync(s => s.ExternalKey == "nav:1002");
            db.ProgramAssistants.Add(new ProgramAssistant { ProgramAssistantId = 9, FirstName = "Pat", LastName = "Observer", Initials = "PO" });
            db.Observations.Add(new Observation
            {
                TutorId = session.TutorId,
                ProgramAssistantId = 9,
                TutoringSessionId = session.Id,
                ScheduledDate = session.StartsAt,
                ObservationNumber = 1,
                Status = ObservationStatus.Scheduled,
            });
            await db.SaveChangesAsync();
        }

        var withoutOne = string.Join('\n', RealExport.Split('\n').Where(l => !l.StartsWith("1002,")));
        await importer.ApplyAsync(await PreviewAsync(withoutOne));

        await using var check = factory.CreateDbContext();
        var observation = await check.Observations.SingleAsync();
        Assert.Equal(ObservationStatus.Scheduled, observation.Status);
        Assert.Equal(1, observation.ObservationNumber);
    }
}
