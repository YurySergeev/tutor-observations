using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using TutorObservations.Tests.Audit;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Tests.Tracking;

public class ObservationRulesTests
{
    private static readonly DateTime Today = new(2026, 10, 22);

    private static TutorRow Row(string? status, DateTime? o1 = null, DateTime? o2 = null) =>
        new() { LastName = "X", User = Guid.NewGuid().ToString("N"), Status = status, Observ1 = o1, Observ2 = o2 };

    [Fact]
    public void Observation_2_is_due_two_weeks_after_observation_1()
    {
        Assert.True(ObservationRules.NeedsObservation2(Row(null, Today.AddDays(-14)), Today));
        Assert.False(ObservationRules.NeedsObservation2(Row(null, Today.AddDays(-13)), Today));
        Assert.False(ObservationRules.NeedsObservation2(Row(null), Today));
        Assert.False(ObservationRules.NeedsObservation2(Row(null, Today.AddDays(-30), Today.AddDays(-1)), Today));
    }

    [Fact]
    public void Pas_never_need_observations_and_cannot_be_scheduled()
    {
        var pa = Row(ObservationRules.StatusPa);
        Assert.False(ObservationRules.NeedsObservation1(pa));
        Assert.False(ObservationRules.CanBeScheduled(pa, Today));
    }

    [Fact]
    public void Scheduling_is_blocked_within_two_weeks_and_after_two_observations()
    {
        Assert.True(ObservationRules.CanBeScheduled(Row(null), Today));
        Assert.False(ObservationRules.CanBeScheduled(Row(null, Today.AddDays(-3)), Today));
        Assert.True(ObservationRules.CanBeScheduled(Row(null, Today.AddDays(-20)), Today));
        Assert.False(ObservationRules.CanBeScheduled(Row(null, Today.AddDays(-40), Today.AddDays(-20)), Today));
    }

    [Fact]
    public void Spacing_is_measured_against_the_session_date_not_today()
    {
        var observedTenDaysAgo = Row(null, Today.AddDays(-10));

        // Blocked today: only 10 days have passed.
        Assert.False(ObservationRules.CanBeObservedOn(observedTenDaysAgo, Today));

        // Allowed 5 days out: that session is 15 days after observation 1.
        Assert.True(ObservationRules.CanBeObservedOn(observedTenDaysAgo, Today.AddDays(5)));

        // Still blocked 3 days out: only 13 days.
        Assert.False(ObservationRules.CanBeObservedOn(observedTenDaysAgo, Today.AddDays(3)));

        // PAs and finished tutors are never observable, whatever the date.
        Assert.False(ObservationRules.CanBeObservedOn(Row(ObservationRules.StatusPa), Today.AddDays(30)));
        Assert.False(ObservationRules.CanBeObservedOn(Row(null, Today.AddDays(-60), Today.AddDays(-40)), Today.AddDays(30)));
    }

    [Fact]
    public void Filters_match_pages_rules()
    {
        var rows = new[]
        {
            Row("New"),                                       // new, needs 1
            Row("New", Today.AddDays(-20)),                    // new, needs 2
            Row("New", Today.AddDays(-5)),                     // new, 2 not due yet
            Row(null),                                        // returning, needs 1
            Row(null, Today.AddDays(-30), Today.AddDays(-2)),  // returning, both done
            Row("PA"),
        };

        int Count(string filter) => ObservationRules.Apply(filter, rows, Today).Count();
        Assert.Equal(6, Count(ObservationRules.All));
        Assert.Equal(3, Count(ObservationRules.NewAll));
        Assert.Equal(2, Count(ObservationRules.ReturningAll));
        Assert.Equal(1, Count(ObservationRules.NewObservation1Needed));
        Assert.Equal(1, Count(ObservationRules.NewObservation2Needed));
        Assert.Equal(1, Count(ObservationRules.ReturningObservation1Needed));
        Assert.Equal(0, Count(ObservationRules.ReturningObservation2Needed));
        Assert.Equal(1, Count(ObservationRules.BothCompleted));
        Assert.Equal(1, Count(ObservationRules.ProgramAssistants));
    }
}

public sealed class TrackingServiceTests : IDisposable
{
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly DbContextOptions<ApplicationDbContext> options;
    private readonly TrackingService service;
    private readonly int semesterId;

    public TrackingServiceTests()
    {
        connection.Open();
        options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        using var db = new ApplicationDbContext(options);
        db.Database.EnsureCreated();
        var semester = new Semester { Name = "Fall 2026", StartDate = new(2026, 8, 24), EndDate = new(2026, 12, 12) };
        db.Semesters.Add(semester);
        db.SaveChanges();
        semesterId = semester.SemesterId;

        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 10, 22, 12, 0, 0, TimeSpan.Zero));
        clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        var dbFactory = new Factory(options);
        service = new TrackingService(dbFactory, clock, new SemesterService(dbFactory, clock, TestAudit.Log(dbFactory, clock)), TestAudit.Log(dbFactory, clock), new FixedCurrentUser(TestAudit.Ga));
    }

    public void Dispose() => connection.Dispose();

    private ApplicationDbContext Db() => new(options);

    private async Task<TutorRow> AddAsync(string user, DateTime? o1 = null, DateTime? o2 = null)
    {
        var row = new TutorRow { LastName = "Tester", FirstName = user, User = user, Status = "New", Observ1 = o1, Observ2 = o2 };
        await service.AddTutorAsync(row);
        return row;
    }

    // Submits a brand-new observation's form (no booking behind it), as Observe now does.
    private Task<SavedForm> SubmitNewAsync(int tutorId, DateTime when) =>
        service.SaveFormAsync(tutorId, null, new ObservationForm { ObservedAt = when }, FormStatus.Submitted, null, null, null);

    [Fact]
    public async Task Grid_dates_create_completed_observations()
    {
        await AddAsync("ann", new DateTime(2026, 9, 1));

        var row = Assert.Single(await service.GetRowsAsync());
        Assert.Equal(new DateTime(2026, 9, 1), row.Observ1);
        await using var db = Db();
        var obs = await db.Observations.SingleAsync();
        Assert.Equal((ObservationStatus.Completed, 1, semesterId), (obs.Status, obs.ObservationNumber!.Value, obs.SemesterId!.Value));
    }

    [Fact]
    public async Task Clearing_a_grid_date_removes_a_hand_entered_observation()
    {
        var row = await AddAsync("ben", new DateTime(2026, 9, 1));
        row.Observ1 = null;
        await service.UpdateTutorAsync(row);

        await using var db = Db();
        Assert.Equal(0, await db.Observations.CountAsync());
    }

    [Fact]
    public async Task Clearing_a_scheduled_observation_keeps_the_row_as_scheduled()
    {
        var row = await AddAsync("cal");
        await using (var db = Db())
        {
            db.Locations.Add(new Location { Name = "CUE 112" });
            await db.SaveChangesAsync();
            db.Observations.Add(new Observation
            {
                TutorId = row.Id, SemesterId = semesterId, LocationId = db.Locations.Single().LocationId,
                ScheduledDate = new DateTime(2026, 9, 3, 14, 0, 0), CompletedDate = new DateTime(2026, 9, 3),
                Status = ObservationStatus.Completed, ObservationNumber = 1,
            });
            await db.SaveChangesAsync();
        }

        row = (await service.GetRowsAsync()).Single();
        row.Observ1 = null;
        await service.UpdateTutorAsync(row);

        await using var check = Db();
        var obs = await check.Observations.SingleAsync();
        Assert.Equal(ObservationStatus.Scheduled, obs.Status);
        Assert.Null(obs.ObservationNumber);
    }

    [Fact]
    public async Task The_grid_counts_every_completed_observation()
    {
        var row = await AddAsync("ivy", new DateTime(2026, 9, 1), new DateTime(2026, 9, 20));
        await using (var db = Db())
        {
            db.Observations.Add(new Observation
            {
                TutorId = row.Id, SemesterId = semesterId, ScheduledDate = new DateTime(2026, 10, 10),
                CompletedDate = new DateTime(2026, 10, 10), ObservationNumber = 3, Status = ObservationStatus.Completed,
            });
            await db.SaveChangesAsync();
        }

        var read = Assert.Single(await service.GetRowsAsync());
        Assert.Equal(3, read.CompletedCount);
        Assert.Equal(2, read.ObsCount); // the requirement count used by the rules stays 0-2
    }

    [Fact]
    public async Task Rejects_duplicate_usernames_and_backwards_dates()
    {
        await AddAsync("dee");
        await Assert.ThrowsAsync<TrackingException>(() => AddAsync("DEE"));
        await Assert.ThrowsAsync<TrackingException>(() => AddAsync("eve", new DateTime(2026, 9, 10), new DateTime(2026, 9, 1)));
    }

    [Fact]
    public async Task Submitting_a_form_completes_the_scheduled_observation()
    {
        var row = await AddAsync("fay");
        await using (var db = Db())
        {
            db.Observations.Add(new Observation
            {
                TutorId = row.Id, SemesterId = semesterId,
                ScheduledDate = new DateTime(2026, 10, 20, 15, 0, 0), Status = ObservationStatus.Scheduled,
            });
            await db.SaveChangesAsync();
        }

        var tabs = await service.ListFormTabsAsync(row.Id);
        var loaded = await service.LoadFormAsync(row.Id, tabs.NextOpenObservationId);
        var form = loaded.Form;
        Assert.Equal(new DateTime(2026, 10, 20, 15, 0, 0), form.ObservedAt); // pre-filled from the schedule
        form.Summary = "Notes";
        form.Scores.Add(new EvalScore { Category = "Independent Learning", Rating = 4 });
        form.Tasks.Add(new TaskAnswer { Question = "Recap the session?", Answer = "Yes" });

        var saved = await service.SaveFormAsync(row.Id, loaded.ObservationId, form, FormStatus.Draft, "user-1", "pa@kent.edu", null);
        Assert.Null((await service.GetRowsAsync()).Single().Observ1); // a draft does not complete it
        Assert.Null(saved.ObservationNumber);                            // and has no number yet

        loaded = await service.LoadFormAsync(row.Id, saved.ObservationId);
        form = loaded.Form;
        Assert.Equal("Notes", form.Summary);
        Assert.Equal(4, Assert.Single(form.Scores).Rating);
        Assert.Equal("Yes", Assert.Single(form.Tasks).Answer);
        await service.SaveFormAsync(row.Id, saved.ObservationId, form, FormStatus.Submitted, "user-1", "pa@kent.edu", null);

        Assert.Equal(new DateTime(2026, 10, 20), (await service.GetRowsAsync()).Single().Observ1);
        await using var check = Db();
        var obs = await check.Observations.Include(o => o.Form).SingleAsync(); // attached to the scheduled row, no new row
        Assert.Equal((ObservationStatus.Completed, 1, FormStatus.Submitted), (obs.Status, obs.ObservationNumber!.Value, obs.Form!.Status));
    }

    [Fact]
    public async Task Submitted_forms_are_numbered_in_completion_order()
    {
        var row = await AddAsync("gus");

        var first = await SubmitNewAsync(row.Id, new DateTime(2026, 10, 1, 10, 0, 0));
        var second = await SubmitNewAsync(row.Id, new DateTime(2026, 10, 20, 10, 0, 0));

        Assert.Equal(((int?)1, (int?)2), (first.ObservationNumber, second.ObservationNumber));
    }

    [Fact]
    public async Task Cannot_clear_a_date_that_has_a_submitted_form()
    {
        var row = await AddAsync("hal");
        await SubmitNewAsync(row.Id, new DateTime(2026, 10, 1, 10, 0, 0));

        row = (await service.GetRowsAsync()).Single();
        row.Observ1 = null;
        await Assert.ThrowsAsync<TrackingException>(() => service.UpdateTutorAsync(row));
    }

    private sealed class Factory(DbContextOptions<ApplicationDbContext> options) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => new(options);
    }
}
