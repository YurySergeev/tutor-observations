using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using TutorObservations.Tests.Audit;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Scheduling;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Tests.Tracking;

public class ObserveNowRulesTests
{
    private static readonly DateTime Today = new(2026, 11, 4);

    [Fact]
    public void Statuses_follow_the_observation_rules()
    {
        Assert.Equal((ObserveNowStatus.NeedsFirst, (DateTime?)null), ObserveNowRules.StatusFor(0, null, Today));
        Assert.Equal((ObserveNowStatus.NextDue, (DateTime?)null), ObserveNowRules.StatusFor(1, Today.AddDays(-20), Today));
        Assert.Equal((ObserveNowStatus.InsideGap, (DateTime?)Today.AddDays(9)), ObserveNowRules.StatusFor(1, Today.AddDays(-5), Today));
        Assert.Equal((ObserveNowStatus.InsideGap, (DateTime?)Today.AddDays(11)), ObserveNowRules.StatusFor(2, Today.AddDays(-3), Today));
        Assert.Equal((ObserveNowStatus.RequirementMet, (DateTime?)null), ObserveNowRules.StatusFor(2, Today.AddDays(-30), Today));
        // Exactly 14 days: the gap is over (same boundary as ObservationRules.NeedsObservation2).
        Assert.Equal(ObserveNowStatus.NextDue, ObserveNowRules.StatusFor(1, Today.AddDays(-14), Today).Status);
    }

    [Fact]
    public void Only_the_warning_statuses_ask_first()
    {
        ObserveNowRow Row(ObserveNowStatus status, int completed, DateTime? last = null, DateTime? gapEnds = null) =>
            new(1, "Tester, Ann", "atester", status, completed, last, gapEnds, null, null);

        Assert.Null(Row(ObserveNowStatus.NeedsFirst, 0).Warning);
        Assert.Null(Row(ObserveNowStatus.NextDue, 1, Today.AddDays(-20)).Warning);
        Assert.Contains("11/13", Row(ObserveNowStatus.InsideGap, 1, Today.AddDays(-5), Today.AddDays(9)).Warning);
        Assert.Contains("Observation 3", Row(ObserveNowStatus.RequirementMet, 2, Today.AddDays(-30)).Warning);
    }
}

public sealed class ObserveNowTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 4, 12, 0, 0);
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestDbFactory factory;
    private readonly TrackingService tracking;
    private readonly SchedulingService scheduling;

    public ObserveNowTests()
    {
        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        var clock = new FakeTimeProvider(new DateTimeOffset(Now, TimeSpan.Zero));
        clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        var semesters = new SemesterService(factory, clock, TestAudit.Log(factory, clock));
        tracking = new TrackingService(factory, clock, semesters, TestAudit.Log(factory, clock), new FixedCurrentUser(TestAudit.Ga));
        scheduling = new SchedulingService(factory, semesters, TestAudit.Log(factory, clock));

        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();
        db.Semesters.Add(new Semester { SemesterId = 1, Name = "Fall 2026", StartDate = new(2026, 8, 24), EndDate = new(2026, 12, 12) });
        db.Tutors.Add(new Tutor { TutorId = 1, LastName = "Tester", FirstName = "Ann", User = "atester", Status = "New" });
        db.Tutors.Add(new Tutor { TutorId = 2, LastName = "Able", FirstName = "Alex", User = "aable", Status = "PA" });
        db.ProgramAssistants.Add(new ProgramAssistant { ProgramAssistantId = 5, FirstName = "Pat", LastName = "Observer", Initials = "PO" });
        db.ProgramAssistants.Add(new ProgramAssistant { ProgramAssistantId = 9, FirstName = "Old", LastName = "Workbook", Initials = "OW" });
        db.SaveChanges();
    }

    public void Dispose() => connection.Dispose();

    private ApplicationDbContext Db() => factory.CreateDbContext();

    private void AddObservation(Observation o)
    {
        using var db = Db();
        db.Observations.Add(o);
        db.SaveChanges();
    }

    private static Observation Completed(int number, DateTime date) => new()
    {
        TutorId = 1, SemesterId = 1, ScheduledDate = date, CompletedDate = date,
        ObservationNumber = number, Status = ObservationStatus.Completed,
    };

    // Observe now: no observation id, me (PA 5) as the observer.
    private Task<SavedForm> ObserveNowAsync(string status, DateTime when, int? observationId = null, ObservationForm? form = null) =>
        tracking.SaveFormAsync(1, observationId, form ?? new ObservationForm { ObservedAt = when }, status, "user-5", "pa@example.com", 5);

    [Fact]
    public async Task Observe_now_tags_its_new_observation_as_a_drop_in_and_the_form_page_does_not()
    {
        var dropIn = await tracking.SaveFormAsync(1, null, new ObservationForm { ObservedAt = Now }, FormStatus.Draft,
            "user-5", "pa@example.com", 5, dropIn: true);
        var ordinary = await tracking.SaveFormAsync(1, null, new ObservationForm { ObservedAt = Now }, FormStatus.Draft,
            "user-5", "pa@example.com", 5);

        await using var db = Db();
        Assert.Equal(AppointmentType.DropIn, (await db.Observations.SingleAsync(o => o.ObservationId == dropIn.ObservationId)).AppointmentType);
        Assert.Null((await db.Observations.SingleAsync(o => o.ObservationId == ordinary.ObservationId)).AppointmentType);
    }

    [Fact]
    public async Task A_first_draft_creates_a_new_observation_and_leaves_the_old_booking_alone()
    {
        AddObservation(new Observation
        {
            TutorId = 1, SemesterId = 1, ProgramAssistantId = 9,
            ScheduledDate = new DateTime(2026, 10, 5, 13, 30, 0), Status = ObservationStatus.Scheduled,
        });

        var saved = await ObserveNowAsync(FormStatus.Draft, Now);

        await using var db = Db();
        var mine = await db.Observations.SingleAsync(o => o.ObservationId == saved.ObservationId);
        Assert.Equal((5, ObservationStatus.Scheduled, (int?)null, (DateTime?)Now),
            (mine.ProgramAssistantId!.Value, mine.Status, mine.ObservationNumber, mine.ScheduledDate));
        var old = await db.Observations.Include(o => o.Form).SingleAsync(o => o.ProgramAssistantId == 9);
        Assert.Equal(ObservationStatus.Scheduled, old.Status);
        Assert.Null(old.Form);
    }

    [Fact]
    public async Task Draft_then_submit_updates_the_same_observation()
    {
        var draft = await ObserveNowAsync(FormStatus.Draft, Now);
        var loaded = await tracking.LoadFormAsync(1, draft.ObservationId);

        var submitted = await ObserveNowAsync(FormStatus.Submitted, Now, draft.ObservationId, loaded.Form);

        Assert.Equal(draft.ObservationId, submitted.ObservationId);
        Assert.Equal(1, submitted.ObservationNumber);
        await using var db = Db();
        var only = await db.Observations.SingleAsync();
        Assert.Equal((ObservationStatus.Completed, (DateTime?)Now.Date), (only.Status, only.CompletedDate));
    }

    [Fact]
    public async Task A_tutor_with_two_observations_gets_observation_3()
    {
        AddObservation(Completed(1, new DateTime(2026, 9, 1)));
        AddObservation(Completed(2, new DateTime(2026, 9, 20)));

        var third = await ObserveNowAsync(FormStatus.Submitted, Now);

        Assert.Equal(3, third.ObservationNumber);
        var row = (await tracking.GetRowsAsync()).Single(r => r.Id == 1);
        Assert.Equal((3, new DateTime(2026, 9, 1), new DateTime(2026, 9, 20)), (row.CompletedCount, row.Observ1!.Value, row.Observ2!.Value));
    }

    [Fact]
    public async Task A_claim_completed_after_an_observe_now_comes_next()
    {
        AddObservation(Completed(1, new DateTime(2026, 9, 1)));
        var thursday = AddSession(new DateTime(2026, 11, 5, 9, 0, 0));
        Assert.True((await scheduling.ClaimAsync(thursday, 5, Now)).Success);

        var wednesday = await ObserveNowAsync(FormStatus.Submitted, Now);
        var claim = ClaimId(thursday);
        Assert.True((await scheduling.CompleteAsync(claim, 5, false, new DateTime(2026, 11, 5, 10, 0, 0))).Success);

        Assert.Equal(2, wednesday.ObservationNumber);
        await using var db = Db();
        Assert.Equal(3, (await db.Observations.SingleAsync(o => o.ObservationId == claim)).ObservationNumber);
    }

    [Fact]
    public async Task A_cancelled_claim_leaves_no_gap()
    {
        AddObservation(Completed(1, new DateTime(2026, 9, 1)));
        var thursday = AddSession(new DateTime(2026, 11, 5, 9, 0, 0));
        await scheduling.ClaimAsync(thursday, 5, Now);
        await ObserveNowAsync(FormStatus.Submitted, Now);

        Assert.True((await scheduling.CancelAsync(ClaimId(thursday), CancelKind.Released, "Observed early", actorObserverId: 5, actorIsAdmin: false, Now)).Success);

        await using var db = Db();
        var numbers = await db.Observations.Where(o => o.ObservationNumber != null).Select(o => o.ObservationNumber!.Value).OrderBy(n => n).ToListAsync();
        Assert.Equal([1, 2], numbers);
    }

    [Fact]
    public async Task A_numbered_observation_keeps_its_number_when_submitted_again()
    {
        var first = await ObserveNowAsync(FormStatus.Submitted, new DateTime(2026, 9, 1, 10, 0, 0));
        await ObserveNowAsync(FormStatus.Submitted, Now);

        var reload = await tracking.LoadFormAsync(1, first.ObservationId);
        reload.Form.Summary = "Corrected notes";
        var again = await ObserveNowAsync(FormStatus.Submitted, new DateTime(2026, 9, 1, 10, 0, 0), first.ObservationId, reload.Form);

        Assert.Equal(1, again.ObservationNumber);
    }

    [Fact]
    public async Task The_picker_leaves_out_pas_and_shows_the_soonest_booking()
    {
        AddObservation(new Observation { TutorId = 1, SemesterId = 1, ProgramAssistantId = 9, ScheduledDate = new DateTime(2026, 10, 1, 9, 0, 0), Status = ObservationStatus.Scheduled }); // past: ignored
        AddObservation(new Observation { TutorId = 1, SemesterId = 1, ProgramAssistantId = 9, ScheduledDate = new DateTime(2026, 11, 10, 9, 0, 0), Status = ObservationStatus.Scheduled });
        AddObservation(new Observation { TutorId = 1, SemesterId = 1, ProgramAssistantId = 5, ScheduledDate = new DateTime(2026, 11, 6, 14, 0, 0), Status = ObservationStatus.Scheduled });

        var rows = await tracking.ListObserveNowAsync();

        var ann = Assert.Single(rows); // Alex Able is a PA
        Assert.Equal((ObserveNowStatus.NeedsFirst, "PO", (DateTime?)new DateTime(2026, 11, 6, 14, 0, 0)),
            (ann.Status, ann.BookedBy, ann.BookedAt));
    }

    private int AddSession(DateTime startsAt)
    {
        using var db = Db();
        var session = new TutoringSession
        {
            ExternalKey = $"k{startsAt:MMddHHmm}", TutorId = 1, StartsAt = startsAt, EndsAt = startsAt.AddHours(1),
            Status = SessionStatus.Scheduled,
        };
        db.TutoringSessions.Add(session);
        db.SaveChanges();
        return session.Id;
    }

    private int ClaimId(int sessionId)
    {
        using var db = Db();
        return db.Observations.Single(o => o.TutoringSessionId == sessionId).ObservationId;
    }
}
