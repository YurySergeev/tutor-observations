using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using TutorObservations.Tests.Audit;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Audit;
using TutorObservations.Web.Data.Import;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Tests.Semesters;

// Each semester has its own roster: a tutor who leaves drops off the next semester without losing
// the observations and forms from the semesters they worked.
public sealed class SemesterRosterTests : IDisposable
{
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestDbFactory factory;
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly FixedCurrentUser user = new(TestAudit.Ga);
    private readonly SemesterService semesters;
    private readonly TrackingService tracking;
    private readonly RosterCsvImporter importer;
    private readonly AppointmentImporter appointments;
    private readonly TutorObservations.Web.Data.Scheduling.SchedulingService scheduling;

    private const int Fall = 1;
    private const int Observer = 5;

    public SemesterRosterTests()
    {
        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        var audit = new AuditLog(factory, clock, user);
        semesters = new SemesterService(factory, clock, audit);
        tracking = new TrackingService(factory, clock, semesters, audit, user);
        importer = new RosterCsvImporter(factory, audit, user);
        appointments = new AppointmentImporter(factory, audit);
        scheduling = new TutorObservations.Web.Data.Scheduling.SchedulingService(factory, semesters, audit);

        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();
        db.ProgramAssistants.Add(new ProgramAssistant { ProgramAssistantId = Observer, FirstName = "Pat", LastName = "Observer", Initials = "PO" });
        db.Semesters.Add(new Semester { SemesterId = Fall, Name = "Fall 2026", StartDate = new(2026, 8, 24), EndDate = new(2026, 12, 12) });
        db.Tutors.AddRange(
            new Tutor { TutorId = 1, LastName = "Adams", FirstName = "Ann", User = "aadams" },
            new Tutor { TutorId = 2, LastName = "Baker", FirstName = "Ben", User = "bbaker", Status = "New" },
            new Tutor { TutorId = 3, LastName = "Cole", FirstName = "Cam", User = "ccole" });
        db.SaveChanges();
        SetToday(new DateTime(2026, 10, 1));
    }

    public void Dispose() => connection.Dispose();

    private void SetToday(DateTime day) => clock.SetUtcNow(new DateTimeOffset(day.AddHours(12), TimeSpan.Zero));

    private void PutOnRoster(int semesterId, params int[] tutorIds)
    {
        using var db = factory.CreateDbContext();
        db.SemesterTutors.AddRange(tutorIds.Select(id => new SemesterTutor { SemesterId = semesterId, TutorId = id }));
        db.SaveChanges();
    }

    private async Task<string[]> UsersIn(int semesterId) =>
        (await tracking.GetRowsForSemesterAsync(semesterId)).Select(r => r.User).Order().ToArray();

    private async Task<int> StartSpringAsync()
    {
        SetToday(new DateTime(2026, 12, 20));
        var result = await semesters.StartNewSemesterAsync("Spring 2027", new DateTime(2027, 1, 19), new DateTime(2027, 5, 8));
        Assert.True(result.Success, result.Error);
        SetToday(new DateTime(2027, 2, 1));
        return result.SemesterId!.Value;
    }

    private static StringReader Csv(params string[] rows) =>
        new("Last Name,First Name,Kent Username,Status\n" + string.Join("\n", rows));

    // ---- Who is on a roster ----------------------------------------------------------------

    [Fact]
    public async Task A_semester_from_before_rosters_counts_every_tutor()
    {
        Assert.Equal(["aadams", "bbaker", "ccole"], await UsersIn(Fall));
    }

    [Fact]
    public async Task Tutors_off_the_roster_are_left_out_of_the_grid_statistics_and_observe_now()
    {
        PutOnRoster(Fall, 1, 3);

        Assert.Equal(["aadams", "ccole"], await UsersIn(Fall));
        Assert.Equal(["aadams", "ccole"], (await tracking.GetRowsAsync()).Select(r => r.User).Order());
        Assert.Equal(["aadams", "ccole"], (await tracking.ListObserveNowAsync()).Select(r => r.User).Order());
    }

    // ---- A new semester --------------------------------------------------------------------

    [Fact]
    public async Task Starting_a_new_semester_carries_the_roster_over()
    {
        PutOnRoster(Fall, 1, 2);

        var spring = await StartSpringAsync();

        Assert.Equal(["aadams", "bbaker"], await UsersIn(spring));
    }

    [Fact]
    public async Task A_semester_added_by_hand_carries_the_previous_roster_over()
    {
        PutOnRoster(Fall, 2, 3);

        var result = await semesters.CreateAsync("Spring 2027", new DateTime(2027, 1, 19), new DateTime(2027, 5, 8));

        Assert.True(result.Success, result.Error);
        Assert.Equal(["bbaker", "ccole"], await UsersIn(result.SemesterId!.Value));
    }

    [Fact]
    public async Task The_semesters_page_shows_how_many_tutors_each_roster_has()
    {
        var spring = await StartSpringAsync();
        await tracking.RemoveFromRosterAsync(3);

        var rows = await semesters.ListAsync();

        Assert.Equal(2, rows.Single(r => r.SemesterId == spring).TutorCount);
        Assert.Equal(3, rows.Single(r => r.SemesterId == Fall).TutorCount);
    }

    // ---- Taking a tutor off ----------------------------------------------------------------

    [Fact]
    public async Task Taking_a_tutor_off_changes_only_the_current_semester_and_keeps_their_history()
    {
        using (var db = factory.CreateDbContext())
        {
            db.Observations.Add(new Observation
            {
                TutorId = 3, SemesterId = Fall, ObservationNumber = 1, Status = ObservationStatus.Completed,
                ScheduledDate = new DateTime(2026, 9, 10), CompletedDate = new DateTime(2026, 9, 10),
            });
            db.SaveChanges();
        }
        var spring = await StartSpringAsync();

        await tracking.RemoveFromRosterAsync(3);

        Assert.Equal(["aadams", "bbaker"], await UsersIn(spring));
        Assert.Equal(["aadams", "bbaker", "ccole"], await UsersIn(Fall));
        var fallRow = (await tracking.GetRowsForSemesterAsync(Fall)).Single(r => r.User == "ccole");
        Assert.Equal(new DateTime(2026, 9, 10), fallRow.Observ1);

        var entry = TestAudit.Entries(factory).Last();
        Assert.Equal(AuditActions.TutorRosterRemove, entry.Action);
        Assert.Contains("Spring 2027", entry.Summary);
    }

    [Fact]
    public async Task The_last_tutor_on_a_roster_cannot_be_taken_off()
    {
        PutOnRoster(Fall, 1);

        var refused = await Assert.ThrowsAsync<TrackingException>(() => tracking.RemoveFromRosterAsync(1));

        Assert.Contains("only tutor", refused.Message);
        Assert.Equal(["aadams"], await UsersIn(Fall));
    }

    [Fact]
    public async Task A_program_assistant_cannot_change_the_roster()
    {
        user.Actor = TestAudit.Pa;

        await Assert.ThrowsAsync<TrackingException>(() => tracking.RemoveFromRosterAsync(1));

        Assert.Equal(["aadams", "bbaker", "ccole"], await UsersIn(Fall));
        Assert.Equal(AuditOutcome.Refused, TestAudit.Entries(factory).Last().Outcome);
    }

    [Fact]
    public async Task A_program_assistant_cannot_add_edit_or_delete_tutors()
    {
        user.Actor = TestAudit.Pa;
        var ann = (await tracking.GetRowsAsync()).Single(r => r.User == "aadams");
        ann.StaffNotes = "changed by a PA";
        ann.Observ1 = new DateTime(2026, 9, 30);

        await Assert.ThrowsAsync<TrackingException>(() => tracking.AddTutorAsync(new TutorRow { LastName = "Diaz", User = "ddiaz" }));
        await Assert.ThrowsAsync<TrackingException>(() => tracking.UpdateTutorAsync(ann));
        await Assert.ThrowsAsync<TrackingException>(() => tracking.DeleteTutorAsync(ann.Id));

        using var db = factory.CreateDbContext();
        Assert.Equal(3, db.Tutors.Count());
        Assert.Null(db.Tutors.Single(t => t.User == "aadams").Notes);
        Assert.Empty(db.Observations);
        Assert.All(TestAudit.Entries(factory), e => Assert.Equal(AuditOutcome.Refused, e.Outcome));
    }

    [Fact]
    public async Task An_edit_from_a_grid_row_loaded_before_someone_elses_edit_is_refused()
    {
        var mine = (await tracking.GetRowsAsync()).Single(r => r.User == "aadams");   // two grids open
        var theirs = (await tracking.GetRowsAsync()).Single(r => r.User == "aadams");

        theirs.StaffNotes = "Theirs";
        await tracking.UpdateTutorAsync(theirs);

        mine.StaffNotes = "Mine";
        var refused = await Assert.ThrowsAsync<TrackingException>(() => tracking.UpdateTutorAsync(mine));

        Assert.Contains("Someone else changed", refused.Message);
        using var db = factory.CreateDbContext();
        Assert.Equal("Theirs", db.Tutors.Single(t => t.User == "aadams").Notes);
    }

    [Fact]
    public async Task A_roster_import_counts_as_a_change_to_an_open_grid_row()
    {
        var open = (await tracking.GetRowsAsync()).Single(r => r.User == "aadams");
        var preview = await importer.AnalyzeAsync(Csv("Adams,Annie,aadams,Returning"));
        await importer.ApplyAsync(preview);

        open.StaffNotes = "From an old row";
        await Assert.ThrowsAsync<TrackingException>(() => tracking.UpdateTutorAsync(open));

        using var db = factory.CreateDbContext();
        Assert.Equal("Annie", db.Tutors.Single(t => t.User == "aadams").FirstName);
    }

    [Fact]
    public async Task Tutors_off_the_roster_are_listed_with_the_last_semester_they_were_on()
    {
        await StartSpringAsync();
        await tracking.RemoveFromRosterAsync(3);

        var off = Assert.Single(await tracking.ListOffRosterAsync());

        Assert.Equal((3, "Cole, Cam", "ccole", "Fall 2026"), (off.Id, off.TutorName, off.User, off.LastOnRoster));
    }

    [Fact]
    public async Task Put_back_returns_a_tutor_to_the_current_roster_unchanged()
    {
        var spring = await StartSpringAsync();
        await tracking.RemoveFromRosterAsync(3);

        await tracking.ReturnToRosterAsync(3);

        Assert.Equal(["aadams", "bbaker", "ccole"], await UsersIn(spring));
        Assert.Empty(await tracking.ListOffRosterAsync());
        var entry = TestAudit.Entries(factory).Last();
        Assert.Equal(AuditActions.TutorRosterAdd, entry.Action);
        Assert.Equal("Put Cole, Cam (ccole) back on the Spring 2027 roster", entry.Summary);
    }

    [Fact]
    public async Task A_program_assistant_cannot_put_a_tutor_back()
    {
        var spring = await StartSpringAsync();
        await tracking.RemoveFromRosterAsync(3);
        user.Actor = TestAudit.Pa;

        await Assert.ThrowsAsync<TrackingException>(() => tracking.ReturnToRosterAsync(3));

        Assert.Equal(["aadams", "bbaker"], await UsersIn(spring));
    }

    // ---- Navigate appointments -------------------------------------------------------------

    // One Spring appointment for Cam Cole, who has been taken off the Spring roster.
    private async Task<ImportPreview> NavigateFileForColeAsync()
    {
        await StartSpringAsync();
        await tracking.RemoveFromRosterAsync(3);
        var csv = "Appointment ID,Student Name,Student Email,Tutor Username,Start Time,End Time,Course,Location\n"
                  + "9001,,,ccole,2/3/2027 10:00 AM,2/3/2027 11:00 AM,MATH 11010,Tri Towers\n";
        return await appointments.AnalyzeAsync(new StringReader(csv));
    }

    [Fact]
    public async Task The_navigate_import_flags_tutors_off_the_roster_and_puts_them_back_by_default()
    {
        var preview = await NavigateFileForColeAsync();

        var off = Assert.Single(preview.OffRoster);
        Assert.Equal(("Cole, Cam", "Spring 2027", 1), (off.TutorName, off.SemesterName, off.Appointments));

        var (added, _, putBack) = await appointments.ApplyAsync(preview);

        Assert.Equal((1, 1), (added, putBack));
        Assert.Contains("ccole", (await tracking.GetRowsAsync()).Select(r => r.User));
    }

    [Fact]
    public async Task Left_off_the_roster_their_appointments_are_saved_but_not_offered_or_claimable()
    {
        var preview = await NavigateFileForColeAsync();
        await appointments.ApplyAsync(preview, putBackOnRoster: false);
        var now = new DateTime(2027, 2, 1, 9, 0, 0);

        using var db = factory.CreateDbContext();
        var session = Assert.Single(db.TutoringSessions);
        var board = await scheduling.ListBoardAsync(Observer, new DateTime(2027, 2, 1), new DateTime(2027, 2, 8), now);
        var claim = await scheduling.ClaimAsync(session.Id, Observer, now);

        Assert.Empty(board);
        Assert.False(claim.Success);
        Assert.Equal(TutorObservations.Web.Data.Scheduling.SchedulingService.NotOnRoster, claim.Error);
        Assert.DoesNotContain("ccole", (await tracking.GetRowsAsync()).Select(r => r.User));
    }

    [Fact]
    public async Task Deleting_a_tutor_takes_them_off_every_roster()
    {
        var spring = await StartSpringAsync();

        await tracking.DeleteTutorAsync(2);

        Assert.Equal(["aadams", "ccole"], await UsersIn(Fall));
        Assert.Equal(["aadams", "ccole"], await UsersIn(spring));
        using var db = factory.CreateDbContext();
        Assert.DoesNotContain(db.SemesterTutors, r => r.TutorId == 2);
    }

    // ---- Adding a tutor in the grid --------------------------------------------------------

    [Fact]
    public async Task A_tutor_added_in_the_grid_joins_the_current_roster()
    {
        PutOnRoster(Fall, 1);

        await tracking.AddTutorAsync(new TutorRow { LastName = "Diaz", FirstName = "Dee", User = "ddiaz", Status = "New" });

        Assert.Equal(["aadams", "ddiaz"], await UsersIn(Fall));
    }

    [Fact]
    public async Task Adding_a_saved_username_puts_that_tutor_back_on_the_roster()
    {
        var spring = await StartSpringAsync();
        await tracking.RemoveFromRosterAsync(2);

        await tracking.AddTutorAsync(new TutorRow { LastName = "Baker", FirstName = "Benjamin", User = "BBaker" });

        Assert.Equal(["aadams", "bbaker", "ccole"], await UsersIn(spring));
        using var db = factory.CreateDbContext();
        var tutor = Assert.Single(db.Tutors.Where(t => t.User == "bbaker"));
        Assert.Equal("Benjamin", tutor.FirstName);
        Assert.Equal(AuditActions.TutorRosterAdd, TestAudit.Entries(factory).Last().Action);
    }

    [Fact]
    public async Task Adding_a_username_that_is_already_on_the_roster_is_refused()
    {
        var refused = await Assert.ThrowsAsync<TrackingException>(() =>
            tracking.AddTutorAsync(new TutorRow { LastName = "Other", User = "aadams" }));

        Assert.Contains("aadams", refused.Message);
    }

    // ---- Roster import ---------------------------------------------------------------------

    [Fact]
    public async Task The_roster_import_is_for_the_newest_semester_unless_another_is_chosen()
    {
        var spring = await StartSpringAsync();

        Assert.Equal(spring, (await importer.AnalyzeAsync(Csv("Adams,Ann,aadams,Returning"))).SemesterId);
        Assert.Equal(Fall, (await importer.AnalyzeAsync(Csv("Adams,Ann,aadams,Returning"), Fall)).SemesterId);
    }

    [Fact]
    public async Task The_roster_import_puts_everyone_in_the_file_on_the_semesters_roster()
    {
        var spring = await StartSpringAsync();
        await tracking.RemoveFromRosterAsync(2);

        var preview = await importer.AnalyzeAsync(Csv("Baker,Ben,bbaker,Returning", "Diaz,Dee,ddiaz,New"));
        Assert.Equal(2, preview.ToJoin);
        var result = await importer.ApplyAsync(preview);

        Assert.Equal(2, result.Joined);
        Assert.Equal(["aadams", "bbaker", "ccole", "ddiaz"], await UsersIn(spring));
        // Fall had no roster rows; starting Spring saved the tutors it was counting, so ddiaz isn't added to it.
        Assert.Equal(["aadams", "bbaker", "ccole"], await UsersIn(Fall));
    }

    [Fact]
    public async Task Tutors_missing_from_the_file_stay_on_the_roster_unless_the_ga_takes_them_off()
    {
        var spring = await StartSpringAsync();
        var file = new[] { "Adams,Ann,aadams,Returning" };

        var preview = await importer.AnalyzeAsync(Csv(file));
        Assert.Equal(["bbaker", "ccole"], preview.Missing.Select(t => t.User).Order());
        Assert.False(preview.CanApplyWith(removeMissing: false)); // nothing else would change
        Assert.True(preview.CanApplyWith(removeMissing: true));

        var result = await importer.ApplyAsync(preview, removeMissing: true);

        Assert.Equal(2, result.Removed);
        Assert.Equal(["aadams"], await UsersIn(spring));
        Assert.Equal(["aadams", "bbaker", "ccole"], await UsersIn(Fall));
        using var db = factory.CreateDbContext();
        Assert.Equal(3, db.Tutors.Count()); // nobody is deleted
    }

    [Fact]
    public async Task A_roster_change_after_the_preview_stops_the_import()
    {
        var spring = await StartSpringAsync();
        var preview = await importer.AnalyzeAsync(Csv("Adams,Ann,aadams,Returning"));

        await tracking.RemoveFromRosterAsync(2);

        await Assert.ThrowsAsync<RosterImportException>(() => importer.ApplyAsync(preview, removeMissing: true));
        Assert.Equal(["aadams", "ccole"], await UsersIn(spring));
    }
}
