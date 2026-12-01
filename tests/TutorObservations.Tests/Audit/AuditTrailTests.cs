using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Audit;
using TutorObservations.Web.Data.Scheduling;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Tests.Audit;

// Each action in the services writes the entry the Activity page will show: the right action,
// outcome, thing and words, and refusals with the reason the page gave.
public class AuditTrailTests : IDisposable
{
    // Tuesday 3 Nov 2026, 9:00 AM. The appointment is Friday 6 Nov at 9:00 AM.
    private static readonly DateTime Now = new(2026, 11, 3, 9, 0, 0);

    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestDbFactory factory;
    private readonly FixedCurrentUser user = new(TestAudit.Pa);
    private readonly SemesterService semesters;
    private readonly SchedulingService scheduling;
    private readonly AvailabilityService availability;
    private readonly TrackingService tracking;

    public AuditTrailTests()
    {
        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        var clock = new FakeTimeProvider(new DateTimeOffset(Now, TimeSpan.Zero));
        clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        var audit = new AuditLog(factory, clock, user);
        semesters = new SemesterService(factory, clock, audit);
        scheduling = new SchedulingService(factory, semesters, audit);
        availability = new AvailabilityService(factory, audit);
        tracking = new TrackingService(factory, clock, semesters, audit, new FixedCurrentUser(TestAudit.Ga));

        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();
        db.Semesters.Add(new Semester { SemesterId = 1, Name = "Fall 2026", StartDate = new DateTime(2026, 8, 24), EndDate = new DateTime(2026, 12, 12) });
        db.Tutors.Add(new Tutor { TutorId = 1, LastName = "Tutor", FirstName = "Test", User = "ttutor", Status = "New" });
        db.ProgramAssistants.AddRange(
            new ProgramAssistant { ProgramAssistantId = 5, FirstName = "Pat", LastName = "Observer", Initials = "PO" },
            new ProgramAssistant { ProgramAssistantId = 6, FirstName = "Sam", LastName = "Second", Initials = "SS" });
        db.TutoringSessions.Add(new TutoringSession
        {
            Id = 10, ExternalKey = "k10", TutorId = 1, Course = "MATH 12002", Location = "CUE 112",
            StartsAt = Now.AddDays(3), EndsAt = Now.AddDays(3).AddHours(1), Status = SessionStatus.Scheduled,
        });
        db.SaveChanges();
    }

    public void Dispose()
    {
        connection.Dispose();
        GC.SuppressFinalize(this);
    }

    private List<AuditEntry> Entries() => TestAudit.Entries(factory);

    private AuditEntry Only(string action) => Assert.Single(Entries(), e => e.Action == action);

    private int ClaimedObservationId()
    {
        using var db = factory.CreateDbContext();
        return db.Observations.Single(o => o.Status == ObservationStatus.Scheduled).ObservationId;
    }

    private static JsonElement Details(AuditEntry entry) => JsonDocument.Parse(entry.Details!).RootElement;

    // ---- Scheduling ---------------------------------------------------------------------------

    [Fact]
    public async Task A_claim_names_the_tutor_and_time_and_points_at_the_new_observation()
    {
        Assert.True((await scheduling.ClaimAsync(10, 5, Now)).Success);

        var entry = Only(AuditActions.ObservationClaim);
        Assert.Equal(AuditOutcome.Succeeded, entry.Outcome);
        Assert.Equal("Claimed Tutor, Test, Fri 6 Nov 9:00 AM", entry.Summary);
        Assert.Equal(("Observation", ClaimedObservationId().ToString()), (entry.EntityType, entry.EntityId));
        Assert.Equal(("pa@example.com", Roles.ProgramAssistant), (entry.UserName, entry.Role));
        Assert.Equal("MATH 12002", Details(entry).GetProperty("Course").GetString());
    }

    [Fact]
    public async Task A_second_claim_on_the_same_appointment_is_recorded_as_refused()
    {
        await scheduling.ClaimAsync(10, 5, Now);
        user.Actor = TestAudit.Ga;

        var second = await scheduling.ClaimAsync(10, 6, Now.AddMinutes(1));

        Assert.False(second.Success);
        var refused = Assert.Single(Entries(), e => e.Outcome == AuditOutcome.Refused);
        Assert.Equal(AuditActions.ObservationClaim, refused.Action);
        Assert.Equal("Tutor, Test, Fri 6 Nov 9:00 AM: Someone is already observing this appointment.", refused.Summary);
        Assert.Equal(("TutoringSession", "10"), (refused.EntityType, refused.EntityId));
        Assert.Equal("ga@example.com", refused.UserName);
    }

    [Fact]
    public async Task A_claim_on_an_appointment_that_is_gone_is_recorded_as_refused()
    {
        await scheduling.ClaimAsync(99, 5, Now);

        var entry = Only(AuditActions.ObservationClaim);
        Assert.Equal(AuditOutcome.Refused, entry.Outcome);
        Assert.Equal("Appointment 99: That appointment no longer exists.", entry.Summary);
    }

    [Fact]
    public async Task A_release_records_its_reason()
    {
        await scheduling.ClaimAsync(10, 5, Now);
        await scheduling.CancelAsync(ClaimedObservationId(), CancelKind.Released, "  Class moved  ", 5, actorIsAdmin: false, Now);

        var entry = Only(AuditActions.ObservationRelease);
        Assert.Equal("Released Tutor, Test, Fri 6 Nov 9:00 AM: Class moved", entry.Summary);
        Assert.Equal("Class moved", Details(entry).GetProperty("Reason").GetString());
    }

    [Fact]
    public async Task An_appointment_cancelled_by_the_student_or_tutor_is_its_own_action()
    {
        await scheduling.ClaimAsync(10, 5, Now);
        await scheduling.CancelAsync(ClaimedObservationId(), CancelKind.AppointmentCancelled, null, 5, actorIsAdmin: false, Now);

        var entry = Only(AuditActions.ObservationAppointmentCancelled);
        Assert.Equal("Marked Tutor, Test, Fri 6 Nov 9:00 AM as cancelled by the student or tutor", entry.Summary);
        Assert.DoesNotContain(Entries(), e => e.Action == AuditActions.ObservationRelease);
    }

    [Fact]
    public async Task A_ga_cancelling_someone_elses_observation_says_whose_it_was()
    {
        await scheduling.ClaimAsync(10, 5, Now);
        user.Actor = TestAudit.Ga;

        await scheduling.CancelAsync(ClaimedObservationId(), CancelKind.Released, "Observer is out sick", 6, actorIsAdmin: true, Now);

        var entry = Only(AuditActions.ObservationRelease);
        Assert.EndsWith("(observer PO)", entry.Summary);
        Assert.Equal("ga@example.com", entry.UserName);
    }

    [Fact]
    public async Task Refused_cancels_are_recorded_with_the_reason_given_on_the_page()
    {
        await scheduling.ClaimAsync(10, 5, Now);
        var id = ClaimedObservationId();

        await scheduling.CancelAsync(id, CancelKind.Released, "Not mine", 6, actorIsAdmin: false, Now);
        await scheduling.CancelAsync(id, CancelKind.Released, "  ", 5, actorIsAdmin: false, Now);

        var refused = Entries().Where(e => e.Outcome == AuditOutcome.Refused).Select(e => e.Summary).ToList();
        Assert.Equal(
        [
            "Tutor, Test, Fri 6 Nov 9:00 AM: You can only cancel your own observations.",
            "Tutor, Test, Fri 6 Nov 9:00 AM: Give a reason for cancelling.",
        ], refused);
    }

    [Fact]
    public async Task Completing_records_the_number_and_a_no_show_says_so()
    {
        await scheduling.ClaimAsync(10, 5, Now);
        var later = Now.AddDays(3).AddHours(2);

        await scheduling.CompleteAsync(ClaimedObservationId(), 5, false, later);

        var entry = Only(AuditActions.ObservationComplete);
        Assert.Equal("Marked Tutor, Test, Fri 6 Nov 9:00 AM completed (Observation 1)", entry.Summary);
        Assert.Equal(1, Details(entry).GetProperty("Number").GetInt32());
    }

    [Fact]
    public async Task Closing_before_the_appointment_starts_is_recorded_as_refused()
    {
        await scheduling.ClaimAsync(10, 5, Now);

        await scheduling.MarkNoShowAsync(ClaimedObservationId(), 5, false, Now);

        var entry = Only(AuditActions.ObservationNoShow);
        Assert.Equal(AuditOutcome.Refused, entry.Outcome);
        Assert.EndsWith("This appointment has not started yet.", entry.Summary);
    }

    [Fact]
    public async Task A_reassign_records_who_it_moved_from_and_to()
    {
        await scheduling.ClaimAsync(10, 5, Now);
        user.Actor = TestAudit.Ga;

        Assert.True((await scheduling.ReassignAsync(10, 6, Now)).Success);

        var entry = Only(AuditActions.ObservationReassign);
        Assert.Equal("Reassigned Tutor, Test, Fri 6 Nov 9:00 AM from PO to SS", entry.Summary);
        var observer = Details(entry).GetProperty("Observer");
        Assert.Equal(("PO", "SS"), (observer.GetProperty("From").GetString(), observer.GetProperty("To").GetString()));
    }

    // ---- Availability -------------------------------------------------------------------------

    [Fact]
    public async Task Availability_added_and_removed_is_recorded_and_an_overlap_is_refused()
    {
        await availability.AddAsync(5, DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(12, 0));
        await availability.AddAsync(5, DayOfWeek.Monday, new TimeOnly(11, 0), new TimeOnly(13, 0));
        var block = (await availability.ListAsync(5)).Single();
        await availability.RemoveAsync(block.Id, 6);
        await availability.RemoveAsync(block.Id, 5);

        var entries = Entries();
        Assert.Equal(
        [
            (AuditActions.AvailabilityAdd, AuditOutcome.Succeeded, "Added availability: Monday 9:00 AM – 12:00 PM"),
            (AuditActions.AvailabilityAdd, AuditOutcome.Refused, "Monday 11:00 AM – 1:00 PM: That overlaps a block you already have on this day."),
            (AuditActions.AvailabilityRemove, AuditOutcome.Refused, "Monday 9:00 AM – 12:00 PM: You can only remove your own availability."),
            (AuditActions.AvailabilityRemove, AuditOutcome.Succeeded, "Removed availability: Monday 9:00 AM – 12:00 PM"),
        ], entries.Select(e => (e.Action, e.Outcome, e.Summary)));
        Assert.Equal(block.Id.ToString(), entries[0].EntityId);
        Assert.Equal(block.Id.ToString(), entries[3].EntityId);
    }

    // ---- Tutors -------------------------------------------------------------------------------

    private static TutorRow Row(int id = 0, string last = "Okafor", string user = "dokafor1", string? status = null,
        DateTime? o1 = null, string notes = "") =>
        new() { Id = id, LastName = last, FirstName = "Dami", User = user, Status = status, Observ1 = o1, StaffNotes = notes };

    [Fact]
    public async Task Adding_a_tutor_points_at_the_new_tutor()
    {
        var row = Row();
        await tracking.AddTutorAsync(row);

        var entry = Only(AuditActions.TutorAdd);
        Assert.Equal("Added Okafor, Dami (dokafor1)", entry.Summary);
        Assert.Equal(("Tutor", row.Id.ToString()), (entry.EntityType, entry.EntityId));
        Assert.Equal("Returning", Details(entry).GetProperty("Status").GetString());
    }

    [Fact]
    public async Task Editing_a_tutor_lists_each_changed_field_old_and_new()
    {
        var row = Row();
        await tracking.AddTutorAsync(row);

        await tracking.UpdateTutorAsync(Row(row.Id, status: "New", o1: new DateTime(2026, 10, 1), notes: "Quieter, sit close"));

        var entry = Only(AuditActions.TutorEdit);
        Assert.Equal("Edited Okafor, Dami: Status, Staff notes, Observ 1", entry.Summary);
        var details = Details(entry);
        Assert.Equal("Returning", details.GetProperty("Status").GetProperty("From").GetString());
        Assert.Equal("New", details.GetProperty("Status").GetProperty("To").GetString());
        Assert.Equal("10/1/2026", details.GetProperty("Observ 1").GetProperty("To").GetString());
        Assert.False(details.TryGetProperty("Last name", out _));
    }

    [Fact]
    public async Task Saving_a_tutor_unchanged_says_so()
    {
        var row = Row();
        await tracking.AddTutorAsync(row);

        await tracking.UpdateTutorAsync(Row(row.Id));

        var entry = Only(AuditActions.TutorEdit);
        Assert.Equal("Saved Okafor, Dami with no changes", entry.Summary);
        Assert.Null(entry.Details);
    }

    [Fact]
    public async Task A_refused_tutor_edit_is_recorded_and_still_shown_to_the_page()
    {
        var ex = await Assert.ThrowsAsync<TrackingException>(() => tracking.AddTutorAsync(Row(user: "ttutor")));

        var entry = Only(AuditActions.TutorAdd);
        Assert.Equal(AuditOutcome.Refused, entry.Outcome);
        Assert.Equal($"Okafor, Dami: {ex.Message}", entry.Summary);
    }

    [Fact]
    public async Task Deleting_a_tutor_records_how_many_observations_went_with_them()
    {
        await scheduling.ClaimAsync(10, 5, Now);

        await tracking.DeleteTutorAsync(1);

        var entry = Only(AuditActions.TutorDelete);
        Assert.Equal("Deleted Tutor, Test (ttutor) and 1 observation", entry.Summary);
        Assert.Equal("1", entry.EntityId);
        await using var db = factory.CreateDbContext();
        Assert.False(await db.Tutors.AnyAsync(t => t.TutorId == 1));
        Assert.False(await db.Observations.AnyAsync());
    }

    // ---- Forms --------------------------------------------------------------------------------

    [Fact]
    public async Task A_submitted_form_is_recorded_without_its_written_feedback()
    {
        var form = new ObservationForm
        {
            ObservedAt = new DateTime(2026, 11, 2, 14, 0, 0),
            Location = "CUE 112",
            Summary = "Worked through limits",
            DidWell = "Clear explanations of limits",
            CouldImprove = "Check understanding more often",
            Goal = "Ask more open questions",
            ActionStep1 = "Pause after each example",
        };

        var saved = await tracking.SaveFormAsync(1, null, form, FormStatus.Submitted, "user-pa", "pa@example.com", 5);

        var entry = Only(AuditActions.FormSubmit);
        Assert.Equal("Submitted the form for Tutor, Test, observed Mon 2 Nov 2:00 PM (Observation 1)", entry.Summary);
        Assert.Equal(("Observation", saved.ObservationId.ToString()), (entry.EntityType, entry.EntityId));
        var stored = entry.Summary + entry.Details;
        Assert.DoesNotContain("limits", stored);
        Assert.DoesNotContain("understanding", stored);
        Assert.DoesNotContain("open questions", stored);
        Assert.DoesNotContain("Pause", stored);
    }

    [Fact]
    public async Task A_draft_and_a_refused_submit_are_recorded_against_the_observation()
    {
        var saved = await tracking.SaveFormAsync(1, null, new ObservationForm(), FormStatus.Draft, "user-pa", "pa@example.com", 5);
        await Assert.ThrowsAsync<TrackingException>(() =>
            tracking.SaveFormAsync(1, saved.ObservationId, new ObservationForm(), FormStatus.Submitted, "user-pa", "pa@example.com", 5));

        var entries = Entries();
        Assert.Equal(AuditActions.FormSaveDraft, entries[0].Action);
        Assert.Equal("Saved a draft form for Tutor, Test (new observation)", entries[0].Summary);
        Assert.Equal(saved.ObservationId.ToString(), entries[0].EntityId);
        Assert.Equal((AuditActions.FormSubmit, AuditOutcome.Refused), (entries[1].Action, entries[1].Outcome));
        Assert.Equal(saved.ObservationId.ToString(), entries[1].EntityId);
    }

    // ---- Semesters ----------------------------------------------------------------------------

    [Fact]
    public async Task Semester_create_edit_and_start_are_recorded()
    {
        var created = await semesters.CreateAsync("Spring 2027", new DateTime(2027, 1, 11), new DateTime(2027, 5, 7));
        await semesters.UpdateAsync(created.SemesterId!.Value, "Spring 2027", new DateTime(2027, 1, 18), new DateTime(2027, 5, 7));
        await semesters.StartNewSemesterAsync("Summer 2027", new DateTime(2027, 5, 17), new DateTime(2027, 8, 6));

        var entries = Entries();
        Assert.Equal("Created Spring 2027 (1/11/2027 to 5/7/2027) with 1 tutor on its roster", entries[0].Summary);
        Assert.Equal(created.SemesterId.ToString(), entries[0].EntityId);
        Assert.Equal("Edited Spring 2027: Start", entries[1].Summary);
        Assert.Equal("1/18/2027", Details(entries[1]).GetProperty("Start").GetProperty("To").GetString());
        Assert.Equal(AuditActions.SemesterStartNew, entries[2].Action);
        Assert.Equal("Started Summer 2027 (5/17/2027 to 8/6/2027) with 1 tutor on its roster; 1 new tutor is now returning", entries[2].Summary);
        Assert.NotNull(entries[2].EntityId);
    }

    [Fact]
    public async Task A_refused_semester_records_the_reason()
    {
        await semesters.CreateAsync("Fall 2026", new DateTime(2027, 1, 11), new DateTime(2027, 5, 7));

        var entry = Only(AuditActions.SemesterCreate);
        Assert.Equal(AuditOutcome.Refused, entry.Outcome);
        Assert.Equal("Fall 2026: There is already a semester called Fall 2026.", entry.Summary);
    }

    // ---- Nothing is written for nothing -------------------------------------------------------

    [Fact]
    public async Task Removing_availability_that_is_already_gone_writes_nothing()
    {
        await availability.RemoveAsync(12345, 5);
        await tracking.DeleteTutorAsync(12345);

        Assert.Empty(Entries());
    }
}
