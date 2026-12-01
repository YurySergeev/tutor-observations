using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using TutorObservations.Tests.Audit;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Statistics;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Tests.Statistics;

public class StatisticsServiceTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 3, 9, 0, 0);
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestDbFactory factory;
    private readonly StatisticsService statistics;

    public StatisticsServiceTests()
    {
        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        var clock = new FakeTimeProvider(new DateTimeOffset(Now, TimeSpan.Zero));
        var semesters = new SemesterService(factory, clock, TestAudit.Log(factory, clock));
        statistics = new StatisticsService(factory, new TrackingService(factory, clock, semesters, TestAudit.Log(factory, clock), new FixedCurrentUser(TestAudit.Ga)), semesters, clock);

        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        connection.Dispose();
        GC.SuppressFinalize(this);
    }

    // One new tutor with nothing, one returning tutor with Observation 1, one PA; two observers.
    private void Seed()
    {
        using var db = factory.CreateDbContext();
        db.Semesters.AddRange(
            new Semester { SemesterId = 1, Name = "Fall 2026", StartDate = new DateTime(2026, 8, 24), EndDate = new DateTime(2026, 12, 12) },
            new Semester { SemesterId = 2, Name = "Spring 2026", StartDate = new DateTime(2026, 1, 12), EndDate = new DateTime(2026, 5, 8) });
        db.Tutors.AddRange(
            new Tutor { TutorId = 1, LastName = "Newcomer", FirstName = "Nia", User = "nnewcomer", Status = "New" },
            new Tutor { TutorId = 2, LastName = "Regular", FirstName = "Rex", User = "rregular" },
            new Tutor { TutorId = 3, LastName = "Helper", FirstName = "Hana", User = "hhelper", Status = "PA" });
        db.ProgramAssistants.AddRange(
            new ProgramAssistant { ProgramAssistantId = 5, FirstName = "Pat", LastName = "Observer", Initials = "PO" },
            new ProgramAssistant { ProgramAssistantId = 6, FirstName = "Sam", LastName = "Second", Initials = "SS" });
        db.SaveChanges();
    }

    private void AddSession(int id, int tutorId, DateTime startsAt, string status = SessionStatus.Scheduled)
    {
        using var db = factory.CreateDbContext();
        db.TutoringSessions.Add(new TutoringSession
        {
            Id = id, ExternalKey = $"k{id}", TutorId = tutorId,
            StartsAt = startsAt, EndsAt = startsAt.AddHours(1), Status = status,
        });
        db.SaveChanges();
    }

    private void AddObservation(
        int tutorId, ObservationStatus status, int? observer = 5, int? sessionId = null, int semesterId = 1,
        DateTime? scheduled = null, DateTime? completed = null, int? number = null)
    {
        using var db = factory.CreateDbContext();
        db.Observations.Add(new Observation
        {
            TutorId = tutorId, ProgramAssistantId = observer, TutoringSessionId = sessionId, SemesterId = semesterId,
            Status = status, ScheduledDate = scheduled, CompletedDate = completed, ObservationNumber = number,
        });
        db.SaveChanges();
    }

    [Fact]
    public async Task There_are_no_statistics_before_the_first_semester_exists()
    {
        Assert.Null(await statistics.GetAsync(includeObservers: true));
    }

    [Fact]
    public async Task The_roster_and_the_observations_of_the_current_semester_are_counted()
    {
        Seed();
        var october = new DateTime(2026, 10, 1, 14, 0, 0);
        AddObservation(2, ObservationStatus.Completed, completed: october, scheduled: october, number: 1);
        AddObservation(1, ObservationStatus.Scheduled, observer: 6, scheduled: Now.AddDays(2));
        AddObservation(1, ObservationStatus.Scheduled, observer: 6, scheduled: Now.AddDays(-1));
        AddObservation(1, ObservationStatus.NoShow, scheduled: Now.AddDays(-9));
        // Last spring is not this semester, for the tutor or for the totals.
        AddObservation(1, ObservationStatus.Completed, semesterId: 2, completed: new DateTime(2026, 3, 3), number: 1);

        var stats = await statistics.GetAsync(includeObservers: true);

        Assert.NotNull(stats);
        Assert.Equal("Fall 2026", stats.SemesterName);
        Assert.Equal(11, stats.Time.Week);
        Assert.Equal(new ProgressCounts(None: 1, One: 0, Both: 0), stats.NewTutors);
        Assert.Equal(new ProgressCounts(None: 0, One: 1, Both: 0), stats.ReturningTutors);
        Assert.Equal(1, stats.ProgramAssistants);
        Assert.Equal(1, stats.ObservationsCounted);
        Assert.Equal(4, stats.ObservationsRequired);

        Assert.Equal(1, stats.Statuses.Completed);
        Assert.Equal(1, stats.Statuses.ScheduledUpcoming);
        Assert.Equal(1, stats.Statuses.ScheduledOverdue);
        Assert.Equal(1, stats.Statuses.NoShow);
        // Observation 1 was on 1 October, more than two weeks ago.
        Assert.Equal(1, stats.Attention.ReadyForObservation2);
        Assert.Equal(1, stats.CompletedPerWeek.Single(w => w.Week == 6).Completed);

        Assert.Equal(
        [
            new ObserverCounts("P. Observer", Completed: 1, Scheduled: 0, NoShow: 1, Released: 0),
            new ObserverCounts("S. Second", Completed: 0, Scheduled: 2, NoShow: 0, Released: 0),
        ], stats.Observers);
    }

    [Fact]
    public async Task The_two_kinds_of_cancellation_come_from_the_appointment_behind_them()
    {
        Seed();
        AddSession(10, 1, Now.AddDays(3));
        AddSession(11, 2, Now.AddDays(4), SessionStatus.Canceled);
        AddObservation(1, ObservationStatus.Canceled, sessionId: 10, scheduled: Now.AddDays(3));
        AddObservation(2, ObservationStatus.Canceled, sessionId: 11, scheduled: Now.AddDays(4));
        AddObservation(2, ObservationStatus.Canceled, scheduled: Now.AddDays(-20));

        var stats = await statistics.GetAsync(includeObservers: true);

        Assert.NotNull(stats);
        Assert.Equal(1, stats.Statuses.Released);
        Assert.Equal(1, stats.Statuses.AppointmentCancelled);
        Assert.Equal(1, stats.Statuses.Canceled);
        Assert.Equal(1, Assert.Single(stats.Observers).Released);
    }

    [Fact]
    public async Task Up_for_grabs_counts_appointments_that_are_still_free()
    {
        Seed();
        // Released twice, still free: one appointment.
        AddSession(10, 1, Now.AddDays(3));
        AddObservation(1, ObservationStatus.Canceled, sessionId: 10);
        AddObservation(1, ObservationStatus.Canceled, observer: 6, sessionId: 10);
        // Released, then picked up by someone else.
        AddSession(11, 2, Now.AddDays(4));
        AddObservation(2, ObservationStatus.Canceled, sessionId: 11);
        AddObservation(2, ObservationStatus.Scheduled, observer: 6, sessionId: 11, scheduled: Now.AddDays(4));
        // Released, but its time has passed.
        AddSession(12, 2, Now.AddDays(-1));
        AddObservation(2, ObservationStatus.Canceled, sessionId: 12);
        // The appointment itself was cancelled.
        AddSession(13, 1, Now.AddDays(5), SessionStatus.Canceled);
        AddObservation(1, ObservationStatus.Canceled, sessionId: 13);
        // Never claimed at all.
        AddSession(14, 1, Now.AddDays(6));

        var stats = await statistics.GetAsync(includeObservers: false);

        Assert.NotNull(stats);
        Assert.Equal(1, stats.Attention.UpForGrabs);
    }

    [Fact]
    public async Task Observer_figures_are_only_returned_when_asked_for()
    {
        Seed();
        AddObservation(2, ObservationStatus.Completed, completed: new DateTime(2026, 10, 1), number: 1);

        var stats = await statistics.GetAsync(includeObservers: false);

        Assert.NotNull(stats);
        Assert.Empty(stats.Observers);
        Assert.Equal(1, stats.Statuses.Completed);
    }
}
