using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using TutorObservations.Tests.Audit;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Tests.Tracking;

// The "Goal from Previous Observation" box on the observation form.
public sealed class PreviousGoalTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 4, 12, 0, 0);
    private const int Spring = 1, Fall = 2;
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestDbFactory factory;
    private readonly TrackingService tracking;

    public PreviousGoalTests()
    {
        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        var clock = new FakeTimeProvider(new DateTimeOffset(Now, TimeSpan.Zero));
        clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        var semesters = new SemesterService(factory, clock, TestAudit.Log(factory, clock));
        tracking = new TrackingService(factory, clock, semesters, TestAudit.Log(factory, clock), new FixedCurrentUser(TestAudit.Ga));

        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();
        db.Semesters.Add(new Semester { SemesterId = Spring, Name = "Spring 2026", StartDate = new(2026, 1, 12), EndDate = new(2026, 5, 8) });
        db.Semesters.Add(new Semester { SemesterId = Fall, Name = "Fall 2026", StartDate = new(2026, 8, 24), EndDate = new(2026, 12, 12) });
        db.Tutors.Add(new Tutor { TutorId = 1, LastName = "Tester", FirstName = "Ann", User = "atester" });
        db.SaveChanges();
    }

    public void Dispose() => connection.Dispose();

    private int Add(int semesterId, int? number, string? goal, string formStatus = FormStatus.Submitted)
    {
        using var db = factory.CreateDbContext();
        var completed = number is not null;
        var observation = new Observation
        {
            TutorId = 1,
            SemesterId = semesterId,
            ObservationNumber = number,
            ScheduledDate = new DateTime(2026, semesterId == Spring ? 2 : 9, 10 + (number ?? 9)),
            Status = completed ? ObservationStatus.Completed : ObservationStatus.Scheduled,
        };
        if (goal is not null)
        {
            observation.Form = new ObservationForm
            {
                Status = formStatus,
                Goal = goal,
                ActionStep1 = goal + " step 1",
                ActionStep2 = goal + " step 2",
            };
        }
        db.Observations.Add(observation);
        db.SaveChanges();
        return observation.ObservationId;
    }

    [Fact]
    public async Task A_new_observation_shows_nothing_when_the_only_goal_is_from_another_semester()
    {
        Add(Spring, 1, "spring goal");

        var loaded = await tracking.LoadFormAsync(1, null);

        Assert.Null(loaded.PreviousGoal);
    }

    [Fact]
    public async Task A_scheduled_observation_shows_the_goal_from_observation_1_this_semester()
    {
        Add(Spring, 1, "spring goal");
        Add(Fall, 1, "fall goal");
        var scheduled = Add(Fall, null, null);

        var loaded = await tracking.LoadFormAsync(1, scheduled);

        Assert.Equal("fall goal", loaded.PreviousGoal?.Goal);
        Assert.Equal("fall goal step 2", loaded.PreviousGoal?.ActionStep2);
    }

    [Fact]
    public async Task A_new_observation_shows_the_latest_goal_this_semester()
    {
        Add(Fall, 1, "first goal");
        Add(Fall, 2, "second goal");

        var loaded = await tracking.LoadFormAsync(1, null);

        Assert.Equal("second goal", loaded.PreviousGoal?.Goal);
    }

    [Fact]
    public async Task A_submitted_observation_shows_the_goal_from_the_one_before_it()
    {
        Add(Fall, 1, "first goal");
        var second = Add(Fall, 2, "second goal");
        Add(Fall, 3, "third goal");

        var loaded = await tracking.LoadFormAsync(1, second);

        Assert.Equal("first goal", loaded.PreviousGoal?.Goal);
    }

    [Fact]
    public async Task Observation_1_and_drafts_give_no_previous_goal()
    {
        var first = Add(Fall, 1, "first goal");
        var draft = Add(Fall, null, "draft goal", FormStatus.Draft);

        Assert.Null((await tracking.LoadFormAsync(1, first)).PreviousGoal);
        // The draft is not submitted, so it never counts; Observation 1 is its previous goal.
        Assert.Equal("first goal", (await tracking.LoadFormAsync(1, draft)).PreviousGoal?.Goal);
    }
}
