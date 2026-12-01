using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using TutorObservations.Tests.Audit;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Audit;
using TutorObservations.Web.Data.Reports;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Tests.Reports;

public class ReportServiceTests : IDisposable
{
    private static readonly DateTime Today = new(2026, 11, 4);
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestDbFactory factory;
    private readonly ReportService reports;

    public ReportServiceTests()
    {
        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        var clock = new FakeTimeProvider(new DateTimeOffset(Today, TimeSpan.Zero));
        var semesters = new SemesterService(factory, clock, TestAudit.Log(factory, clock));
        reports = new ReportService(factory, new TrackingService(factory, clock, semesters, TestAudit.Log(factory, clock), new FixedCurrentUser(TestAudit.Ga)), semesters, TestAudit.Log(factory, clock, TestAudit.Ga));

        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();

        db.Semesters.Add(new Semester
        {
            SemesterId = 1,
            Name = "Fall 2026",
            StartDate = new DateTime(2026, 8, 24),
            EndDate = new DateTime(2026, 12, 12),
        });
        db.Locations.Add(new Location { LocationId = 1, Name = "CUE 112" });
        db.Tutors.Add(new Tutor
        {
            TutorId = 1, LastName = "Adamou", FirstName = "Zara", User = "zadamou",
            Status = "New", Notes = "Quieter, sit close",
        });
        db.ProgramAssistants.Add(new ProgramAssistant
        {
            ProgramAssistantId = 5, FirstName = "Pat", LastName = "Observer", Initials = "PO",
        });
        db.Observations.Add(new Observation
        {
            ObservationId = 1, TutorId = 1, ProgramAssistantId = 5, LocationId = 1, SemesterId = 1,
            ObservationNumber = 1, Status = ObservationStatus.Completed,
            ScheduledDate = new DateTime(2026, 10, 1, 14, 0, 0),
            CompletedDate = new DateTime(2026, 10, 1, 15, 0, 0),
        });
        db.SaveChanges();
    }

    public void Dispose()
    {
        connection.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Each_download_is_recorded_with_the_report_semester_and_row_count()
    {
        await reports.TutorProgressAsync();
        await reports.ObservationDetailAsync();

        var entries = TestAudit.Entries(factory);
        Assert.Equal(
        [
            "Downloaded the tutor progress report for Fall 2026 (1 row)",
            "Downloaded the observation detail report for Fall 2026 (1 row)",
        ], entries.Select(e => e.Summary));
        Assert.All(entries, e => Assert.Equal((AuditActions.ReportDownload, "ga@example.com"), (e.Action, e.UserName)));
        Assert.Equal(("Report", "tutor progress"), (entries[0].EntityType, entries[0].EntityId));
    }

    [Fact]
    public async Task Observation_detail_says_whether_it_was_a_scheduled_appointment_or_a_drop_in()
    {
        await using (var db = factory.CreateDbContext())
        {
            var observation = await db.Observations.SingleAsync();
            observation.AppointmentType = AppointmentType.DropIn;
            observation.MeetingType = MeetingType.Virtual;

            await db.SaveChangesAsync();
        }

        var rows = await reports.ObservationDetailAsync();

        var column = Array.IndexOf(rows[0], "Appointment Type");
        Assert.True(column > 0);
        Assert.Equal("Drop-in", rows[1][column]);

        var meetingColumn = Array.IndexOf(rows[0], "Meeting Type");
        Assert.True(meetingColumn > 0);
        Assert.Equal("Virtual", rows[1][meetingColumn]);
    }

    [Fact]
    public async Task Tutor_progress_has_a_header_and_one_row_per_tutor()
    {
        var rows = await reports.TutorProgressAsync();

        Assert.Equal("#", rows[0][0]);
        Assert.Equal("Staff Notes", rows[0][^1]);

        var zara = rows.Single(r => r[3] == "zadamou");
        Assert.Equal("Adamou", zara[1]);
        Assert.Equal("New", zara[4]);
        Assert.Equal("10/1/2026", zara[5]);   // observation 1
        Assert.Equal("", zara[6]);            // observation 2 not done
        Assert.Equal("1", zara[7]);
        Assert.Equal("Quieter, sit close", zara[8]);
    }

    [Fact]
    public async Task Returning_and_pa_statuses_read_as_words_not_codes()
    {
        await using (var db = factory.CreateDbContext())
        {
            db.Tutors.Add(new Tutor { TutorId = 2, LastName = "Ames", FirstName = "Jade", User = "james8" });
            db.Tutors.Add(new Tutor { TutorId = 3, LastName = "Guy", FirstName = "Mackenzie", User = "mguy9", Status = "PA" });
            await db.SaveChangesAsync();
        }

        var rows = await reports.TutorProgressAsync();

        Assert.Equal("Returning", rows.Single(r => r[3] == "james8")[4]);
        Assert.Equal("Program Assistant", rows.Single(r => r[3] == "mguy9")[4]);
    }

    [Fact]
    public async Task Observation_detail_carries_the_facts_of_each_observation()
    {
        var rows = await reports.ObservationDetailAsync();

        Assert.Equal("Tutor Last Name", rows[0][0]);

        var row = rows[1];
        Assert.Equal("Adamou", row[0]);
        Assert.Equal("zadamou", row[2]);
        Assert.Equal("1", row[3]);
        Assert.Equal("Completed", row[4]);
        Assert.Equal("10/1/2026", row[5]);
        Assert.Equal("2:00 PM", row[6]);
        Assert.Equal("Pat Observer", row[8]);
        Assert.Equal("CUE 112", row[10]);
        Assert.Equal("Not started", row[12]);
    }

    [Fact]
    public async Task Observation_detail_covers_only_the_current_semester()
    {
        await using (var db = factory.CreateDbContext())
        {
            db.Semesters.Add(new Semester
            {
                SemesterId = 2, Name = "Spring 2026",
                StartDate = new DateTime(2026, 1, 19), EndDate = new DateTime(2026, 5, 9),
            });
            db.Observations.Add(new Observation
            {
                ObservationId = 2, TutorId = 1, SemesterId = 2, ObservationNumber = 1,
                Status = ObservationStatus.Completed,
                ScheduledDate = new DateTime(2026, 3, 2), CompletedDate = new DateTime(2026, 3, 2),
            });
            await db.SaveChangesAsync();
        }

        var rows = await reports.ObservationDetailAsync();

        Assert.Equal(2, rows.Count);           // header and the one Fall 2026 observation
        Assert.Equal("10/1/2026", rows[1][5]);
    }

    [Fact]
    public async Task Observation_detail_never_carries_written_feedback()
    {
        await using (var db = factory.CreateDbContext())
        {
            db.ObservationForms.Add(new ObservationForm
            {
                ObservationId = 1,
                DidWell = "SECRET-PRAISE",
                CouldImprove = "SECRET-CRITICISM",
                Summary = "SECRET-SUMMARY",
                Status = FormStatus.Submitted,
                PostMeetingDate = new DateTime(2026, 10, 3),
            });
            await db.SaveChangesAsync();
        }

        var text = string.Join('|', (await reports.ObservationDetailAsync()).SelectMany(r => r));

        Assert.DoesNotContain("SECRET", text);
        Assert.Contains("10/3/2026", text);   // the post-meeting date is a fact, and is included
        Assert.Contains("Submitted", text);
    }

    [Fact]
    public async Task The_semester_name_is_available_for_the_file_name()
    {
        Assert.Equal("Fall 2026", await reports.CurrentSemesterNameAsync());
    }
}
