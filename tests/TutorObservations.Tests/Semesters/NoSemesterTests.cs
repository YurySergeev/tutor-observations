using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using TutorObservations.Tests.Audit;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Audit;
using TutorObservations.Web.Data.Scheduling;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Tests.Semesters;

// Before anyone adds a semester, nothing may create an observation: it would have no semester, so it
// would count nowhere and slip past the one-Observation-1-per-semester index.
public sealed class NoSemesterTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 3, 9, 0, 0);
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestDbFactory factory;
    private readonly TrackingService tracking;
    private readonly SchedulingService scheduling;

    public NoSemesterTests()
    {
        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        var clock = new FakeTimeProvider(new DateTimeOffset(Now, TimeSpan.Zero));
        clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        var user = new FixedCurrentUser(TestAudit.Ga);
        var audit = new AuditLog(factory, clock, user);
        var semesters = new SemesterService(factory, clock, audit);
        tracking = new TrackingService(factory, clock, semesters, audit, user);
        scheduling = new SchedulingService(factory, semesters, audit);

        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();
        db.Tutors.Add(new Tutor { TutorId = 1, LastName = "Tutor", FirstName = "Test", User = "ttutor" });
        db.ProgramAssistants.Add(new ProgramAssistant { ProgramAssistantId = 5, FirstName = "Pat", LastName = "Observer", Initials = "PO" });
        db.TutoringSessions.Add(new TutoringSession
        {
            Id = 10, ExternalKey = "k10", TutorId = 1,
            StartsAt = Now.AddDays(3), EndsAt = Now.AddDays(3).AddHours(1), Status = SessionStatus.Scheduled,
        });
        db.SaveChanges();
    }

    public void Dispose() => connection.Dispose();

    private int Observations()
    {
        using var db = factory.CreateDbContext();
        return db.Observations.Count();
    }

    [Fact]
    public async Task A_claim_is_refused()
    {
        var result = await scheduling.ClaimAsync(10, 5, Now);

        Assert.False(result.Success);
        Assert.Equal(SemesterService.NoSemesterYet, result.Error);
        Assert.Equal(0, Observations());
    }

    [Fact]
    public async Task A_new_form_is_refused()
    {
        var refused = await Assert.ThrowsAsync<TrackingException>(() =>
            tracking.SaveFormAsync(1, null, new ObservationForm { ObservedAt = Now }, FormStatus.Draft, TestAudit.Pa.UserId, "pa", 5));

        Assert.Equal(SemesterService.NoSemesterYet, refused.Message);
        Assert.Equal(0, Observations());
    }

    [Fact]
    public async Task Observation_dates_on_the_grid_are_refused_before_anything_is_saved()
    {
        var refused = await Assert.ThrowsAsync<TrackingException>(() =>
            tracking.AddTutorAsync(new TutorRow { LastName = "New", User = "nnew", Observ1 = Now.Date }));

        Assert.Equal(SemesterService.NoSemesterYet, refused.Message);
        using var db = factory.CreateDbContext();
        Assert.False(db.Tutors.Any(t => t.User == "nnew"));
        Assert.Equal(0, db.Observations.Count());
    }

    [Fact]
    public async Task Tutors_can_still_be_added_without_dates()
    {
        await tracking.AddTutorAsync(new TutorRow { LastName = "New", User = "nnew" });

        Assert.Contains(await tracking.GetRowsAsync(), r => r.User == "nnew");
    }
}
