using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Scheduling;

namespace TutorObservations.Tests.Scheduling;

public class SchedulingServiceTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 3, 9, 0, 0);
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestDbFactory factory;
    private readonly SchedulingService service;

    public SchedulingServiceTests()
    {
        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        service = new SchedulingService(factory);

        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();

        db.Semesters.Add(new Semester
        {
            SemesterId = 1, Name = "Fall 2026",
            StartDate = new DateTime(2026, 8, 24), EndDate = new DateTime(2026, 12, 12)
        });
        db.Tutors.Add(new Tutor { TutorId = 1, LastName = "Tutor", FirstName = "Test", User = "ttutor" });
        db.ProgramAssistants.Add(new ProgramAssistant { ProgramAssistantId = 5, FirstName = "Pat", LastName = "Observer", Initials = "PO" });
        db.TutoringSessions.Add(new TutoringSession
        {
            Id = 10, ExternalKey = "k10", TutorId = 1,
            StartsAt = Now.AddDays(3), EndsAt = Now.AddDays(3).AddHours(1),
            Status = SessionStatus.Scheduled
        });
        db.SaveChanges();
    }

    public void Dispose()
    {
        connection.Dispose();
        GC.SuppressFinalize(this);
    }

    private void AddObserver(int id, string initials)
    {
        using var db = factory.CreateDbContext();
        db.ProgramAssistants.Add(new ProgramAssistant { ProgramAssistantId = id, FirstName = "Sam", LastName = "Second", Initials = initials });
        db.SaveChanges();
    }

    [Fact]
    public async Task Claiming_creates_a_scheduled_observation_linked_to_the_session()
    {
        var result = await service.ClaimAsync(sessionId: 10, programAssistantId: 5, now: Now);

        Assert.True(result.Success);

        await using var db = factory.CreateDbContext();
        var observation = await db.Observations.SingleAsync();
        Assert.Equal(10, observation.TutoringSessionId);
        Assert.Equal(1, observation.TutorId);
        Assert.Equal(5, observation.ProgramAssistantId);
        Assert.Equal(ObservationStatus.Scheduled, observation.Status);
        Assert.Equal(1, observation.ObservationNumber);
        // Without this the tracking grid, which scopes every query by semester, never sees the claim.
        Assert.Equal(1, observation.SemesterId);
        Assert.Equal(Now.AddDays(3), observation.ScheduledDate);
    }

    [Fact]
    public async Task A_session_cannot_be_claimed_twice()
    {
        await service.ClaimAsync(10, 5, Now);
        AddObserver(6, "SS");

        var second = await service.ClaimAsync(10, 6, Now);

        Assert.False(second.Success);
        await using var db = factory.CreateDbContext();
        Assert.Equal(1, await db.Observations.CountAsync());
    }

    [Fact]
    public async Task Claiming_a_session_that_does_not_exist_is_refused()
    {
        var result = await service.ClaimAsync(sessionId: 999, programAssistantId: 5, now: Now);

        Assert.False(result.Success);
        Assert.NotNull(result.Error);
    }
}
