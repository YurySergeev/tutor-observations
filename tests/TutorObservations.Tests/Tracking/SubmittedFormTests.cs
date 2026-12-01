using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using TutorObservations.Tests.Audit;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Audit;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Tests.Tracking;

// A submitted form is an evaluation on record: it stays submitted, and only the person who wrote it,
// a GA or the Dept Head can change it.
public sealed class SubmittedFormTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 4, 12, 0, 0);
    private static readonly AuditActor OtherPa = new("user-pa2", "pa2@example.com", Roles.ProgramAssistant);
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestDbFactory factory;
    private readonly FixedCurrentUser user = new(TestAudit.Pa);
    private readonly TrackingService tracking;

    public SubmittedFormTests()
    {
        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        var clock = new FakeTimeProvider(new DateTimeOffset(Now, TimeSpan.Zero));
        clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        var audit = new AuditLog(factory, clock, user);
        tracking = new TrackingService(factory, clock, new SemesterService(factory, clock, audit), audit, user);

        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();
        db.Semesters.Add(new Semester { SemesterId = 1, Name = "Fall 2026", StartDate = new(2026, 8, 24), EndDate = new(2026, 12, 12) });
        db.Tutors.Add(new Tutor { TutorId = 1, LastName = "Tester", FirstName = "Ann", User = "atester" });
        db.SaveChanges();
    }

    public void Dispose() => connection.Dispose();

    // Saves as whoever `user` is now, the way the page does.
    private async Task<SavedForm> SaveAs(AuditActor actor, int? observationId, ObservationForm form, string status)
    {
        user.Actor = actor;
        return await tracking.SaveFormAsync(1, observationId, form, status, actor.UserId, actor.UserName, null);
    }

    private async Task<ObservationForm> Load(int observationId) => (await tracking.LoadFormAsync(1, observationId)).Form;

    private async Task<int> SubmitAsPa()
    {
        var saved = await SaveAs(TestAudit.Pa, null, new ObservationForm { ObservedAt = Now, DidWell = "Clear steps" }, FormStatus.Submitted);
        return saved.ObservationId;
    }

    private ObservationForm Saved()
    {
        using var db = factory.CreateDbContext();
        return db.ObservationForms.AsNoTracking().Single();
    }

    [Fact]
    public async Task A_submitted_form_cannot_go_back_to_being_a_draft()
    {
        var id = await SubmitAsPa();

        var refused = await Assert.ThrowsAsync<TrackingException>(async () =>
            await SaveAs(TestAudit.Pa, id, await Load(id), FormStatus.Draft));

        Assert.Contains("submitted", refused.Message);
        Assert.Equal(FormStatus.Submitted, Saved().Status);
        using var db = factory.CreateDbContext();
        var observation = db.Observations.Single();
        Assert.Equal(ObservationStatus.Completed, observation.Status);
        Assert.Equal(1, observation.ObservationNumber);
    }

    [Fact]
    public async Task Another_pa_cannot_change_a_submitted_form()
    {
        var id = await SubmitAsPa();
        var form = await Load(id);
        form.DidWell = "Rewritten by someone else";

        await Assert.ThrowsAsync<TrackingException>(() => SaveAs(OtherPa, id, form, FormStatus.Submitted));

        Assert.Equal("Clear steps", Saved().DidWell);
        Assert.Equal(AuditOutcome.Refused, TestAudit.Entries(factory).Last().Outcome);
    }

    [Fact]
    public async Task The_writer_and_admins_can_correct_a_submitted_form_and_each_change_is_recorded()
    {
        var id = await SubmitAsPa();

        var mine = await Load(id);
        mine.DidWell = "Clear steps, good questions";
        await SaveAs(TestAudit.Pa, id, mine, FormStatus.Submitted);

        var ga = await Load(id);
        ga.DidWell = "Clear steps, good questions.";
        await SaveAs(TestAudit.Ga, id, ga, FormStatus.Submitted);

        var saved = Saved();
        Assert.Equal("Clear steps, good questions.", saved.DidWell);
        Assert.Equal(TestAudit.Pa.UserId, saved.ObserverId); // still the person who wrote it
        var changes = TestAudit.Entries(factory).Where(e => e.Summary.StartsWith("Changed the submitted form")).ToList();
        Assert.Equal(2, changes.Count);
        Assert.DoesNotContain(changes, e => e.Summary.Contains("good questions") || (e.Details ?? "").Contains("good questions"));
    }

    [Fact]
    public async Task A_second_form_for_the_same_observation_is_refused_with_a_message()
    {
        // Two people started the form for one observation at once: the second save hits the
        // one-form-per-observation index. That used to end the page; now it is a message.
        var first = await SaveAs(TestAudit.Pa, null, new ObservationForm { ObservedAt = Now, Subject = "First" }, FormStatus.Draft);

        var refused = await Assert.ThrowsAsync<TrackingException>(() =>
            SaveAs(OtherPa, first.ObservationId, new ObservationForm { ObservedAt = Now, Subject = "Second" }, FormStatus.Draft));

        Assert.Contains("still on this page", refused.Message);
        Assert.Equal("First", Saved().Subject);
    }

    [Fact]
    public async Task A_save_from_a_page_opened_before_someone_elses_save_is_refused()
    {
        var draft = await SaveAs(TestAudit.Pa, null, new ObservationForm { ObservedAt = Now }, FormStatus.Draft);
        var mine = await Load(draft.ObservationId);   // two pages open on the same form
        var theirs = await Load(draft.ObservationId);

        theirs.Subject = "Theirs";
        await SaveAs(TestAudit.Ga, draft.ObservationId, theirs, FormStatus.Draft);

        mine.Subject = "Mine";
        var refused = await Assert.ThrowsAsync<TrackingException>(() => SaveAs(TestAudit.Pa, draft.ObservationId, mine, FormStatus.Draft));

        Assert.Contains("Someone else saved this form", refused.Message);
        Assert.Equal("Theirs", Saved().Subject);
    }

    // ---- Earlier versions ------------------------------------------------------------------

    [Fact]
    public async Task Changing_a_submitted_form_keeps_the_version_it_replaced()
    {
        var id = await SubmitAsPa();

        var first = await Load(id);
        first.DidWell = "Clear steps, good questions";
        await SaveAs(TestAudit.Pa, id, first, FormStatus.Submitted);

        var second = await Load(id);
        second.Goal = "Ask more open questions";
        await SaveAs(TestAudit.Ga, id, second, FormStatus.Submitted);

        var revisions = await tracking.ListFormRevisionsAsync(id);

        Assert.Equal(2, revisions.Count);
        var newest = revisions[0];
        Assert.Equal(TestAudit.Ga.UserName, newest.ReplacedBy);
        Assert.Equal(["Goal"], newest.ChangedFields);
        Assert.Equal("Clear steps, good questions", newest.Before.DidWell);
        var oldest = revisions[1];
        Assert.Equal(TestAudit.Pa.UserName, oldest.ReplacedBy);
        Assert.Equal(["Did well"], oldest.ChangedFields);
        Assert.Equal("Clear steps", oldest.Before.DidWell);   // what was first submitted
    }

    [Fact]
    public async Task Drafts_the_first_submit_and_a_save_with_no_changes_keep_no_versions()
    {
        var draft = await SaveAs(TestAudit.Pa, null, new ObservationForm { ObservedAt = Now }, FormStatus.Draft);
        var form = await Load(draft.ObservationId);
        form.Subject = "Chemistry";
        await SaveAs(TestAudit.Pa, draft.ObservationId, form, FormStatus.Draft);
        await SaveAs(TestAudit.Pa, draft.ObservationId, await Load(draft.ObservationId), FormStatus.Submitted);

        await SaveAs(TestAudit.Pa, draft.ObservationId, await Load(draft.ObservationId), FormStatus.Submitted); // nothing changed

        Assert.Empty(await tracking.ListFormRevisionsAsync(draft.ObservationId));
        Assert.StartsWith("Saved the submitted form", TestAudit.Entries(factory).Last().Summary);
    }

    [Fact]
    public async Task The_audit_entry_names_the_changed_fields_but_never_their_text()
    {
        var id = await SubmitAsPa();
        var form = await Load(id);
        form.CouldImprove = "Slow down when explaining";
        form.Scores.Add(new EvalScore { Category = "Independent Learning", Rating = 3 });
        await SaveAs(TestAudit.Pa, id, form, FormStatus.Submitted);

        var entry = TestAudit.Entries(factory).Last();

        Assert.Contains("Could do better", entry.Summary);
        Assert.Contains("Rubric: Independent Learning", entry.Summary);
        Assert.DoesNotContain("Slow down", entry.Summary + entry.Details);
    }

    [Fact]
    public async Task Saving_someone_elses_draft_keeps_them_as_the_observer()
    {
        var draft = await SaveAs(TestAudit.Pa, null, new ObservationForm { ObservedAt = Now }, FormStatus.Draft);

        var form = await Load(draft.ObservationId);
        form.Subject = "Chemistry 101";
        await SaveAs(TestAudit.Ga, draft.ObservationId, form, FormStatus.Draft);

        Assert.Equal(TestAudit.Pa.UserId, Saved().ObserverId);
        Assert.Equal("Chemistry 101", Saved().Subject);
    }
}
