using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using TutorObservations.Tests.Audit;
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
        var clock = new FakeTimeProvider(new DateTimeOffset(Now, TimeSpan.Zero));
        var audit = TestAudit.Log(factory, clock);
        service = new SchedulingService(factory, new SemesterService(factory, clock, audit), audit);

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

    private int ClaimedObservationId()
    {
        using var db = factory.CreateDbContext();
        return db.Observations.Single(o => o.Status == ObservationStatus.Scheduled).ObservationId;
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
        Assert.Null(observation.ObservationNumber); // numbered when it is completed, not when claimed
        Assert.Equal(AppointmentType.Scheduled, observation.AppointmentType); // a claim is a booked appointment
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

    // The check in ClaimAsync covers two clicks a minute apart. Two clicks in the same instant both
    // pass that check, so the database has the last word: a unique index on live claims.
    [Fact]
    public async Task The_database_refuses_a_second_live_claim_on_the_same_appointment()
    {
        AddObserver(6, "SS");
        await using var db = factory.CreateDbContext();
        db.Observations.Add(new Observation
        {
            TutorId = 1, ProgramAssistantId = 5, TutoringSessionId = 10, SemesterId = 1,
            ScheduledDate = Now.AddDays(3), Status = ObservationStatus.Scheduled,
        });
        db.Observations.Add(new Observation
        {
            TutorId = 1, ProgramAssistantId = 6, TutoringSessionId = 10, SemesterId = 1,
            ScheduledDate = Now.AddDays(3), Status = ObservationStatus.Scheduled,
        });

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        await using var check = factory.CreateDbContext();
        Assert.Equal(0, await check.Observations.CountAsync());
    }

    [Fact]
    public async Task The_second_observer_is_told_why_and_the_board_shows_who_has_it()
    {
        AddObserver(6, "SS");
        Assert.True((await service.ClaimAsync(10, 5, Now)).Success);

        // A minute later, from a page that still shows the Claim button.
        var second = await service.ClaimAsync(10, 6, Now.AddMinutes(1));

        Assert.False(second.Success);
        Assert.Equal("Someone is already observing this appointment.", second.Error);

        var row = Assert.Single(await service.ListBoardAsync(6, Now.Date, Now.Date.AddDays(14), Now.AddMinutes(1)));
        Assert.False(row.Claimable);
        Assert.Equal("PO", row.ObserverInitials);
    }

    [Fact]
    public async Task Claiming_a_session_that_does_not_exist_is_refused()
    {
        var result = await service.ClaimAsync(sessionId: 999, programAssistantId: 5, now: Now);

        Assert.False(result.Success);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task Cancelling_frees_the_appointment_for_someone_else()
    {
        await service.ClaimAsync(10, 5, Now);

        var cancelled = await service.CancelAsync(ClaimedObservationId(), CancelKind.Released, "Double booked", actorObserverId: 5, actorIsAdmin: false, Now);
        Assert.True(cancelled.Success);

        var reclaimed = await service.ClaimAsync(10, 5, Now);
        Assert.True(reclaimed.Success);
    }

    [Fact]
    public async Task Cancelling_needs_a_reason()
    {
        await service.ClaimAsync(10, 5, Now);

        var result = await service.CancelAsync(ClaimedObservationId(), CancelKind.Released, "   ", actorObserverId: 5, actorIsAdmin: false, Now);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task A_no_show_does_not_count_toward_the_two()
    {
        await service.ClaimAsync(10, 5, Now);

        var marked = await service.MarkNoShowAsync(ClaimedObservationId(), 5, false, now: Now.AddDays(3).AddHours(1));
        Assert.True(marked.Success);

        await using var db = factory.CreateDbContext();
        Assert.Equal(0, await db.Observations.CountAsync(o => o.Status == ObservationStatus.Completed));
        Assert.Equal(1, await db.Observations.CountAsync(o => o.Status == ObservationStatus.NoShow));
        // The number is handed back, so the next claim is still observation 1.
        Assert.Null((await db.Observations.SingleAsync()).ObservationNumber);
    }

    [Fact]
    public async Task Completing_counts_toward_the_two_and_records_the_date()
    {
        await service.ClaimAsync(10, 5, Now);
        var when = Now.AddDays(3).AddHours(1);

        var completed = await service.CompleteAsync(ClaimedObservationId(), 5, false, now: when);

        Assert.True(completed.Success);
        await using var db = factory.CreateDbContext();
        var observation = await db.Observations.SingleAsync();
        Assert.Equal(ObservationStatus.Completed, observation.Status);
        Assert.Equal(when, observation.CompletedDate);
        Assert.Equal(1, observation.ObservationNumber);
    }

    [Fact]
    public async Task Only_the_observer_or_an_admin_can_complete_or_mark_a_no_show()
    {
        await service.ClaimAsync(10, 5, Now);
        var after = Now.AddDays(3).AddHours(1);

        var notMine = await service.CompleteAsync(ClaimedObservationId(), 6, false, after);
        var notMineEither = await service.MarkNoShowAsync(ClaimedObservationId(), 6, false, after);

        Assert.False(notMine.Success);
        Assert.False(notMineEither.Success);
        Assert.Contains("your own", notMine.Error);
        await using (var db = factory.CreateDbContext())
        {
            Assert.Equal(ObservationStatus.Scheduled, (await db.Observations.SingleAsync()).Status);
        }

        Assert.True((await service.CompleteAsync(ClaimedObservationId(), 6, true, after)).Success); // a GA or the Dept Head
    }

    [Fact]
    public async Task Completing_takes_the_number_after_the_highest()
    {
        await using (var db = factory.CreateDbContext())
        {
            db.Observations.Add(new Observation
            {
                TutorId = 1, SemesterId = 1, ScheduledDate = new DateTime(2026, 9, 1),
                CompletedDate = new DateTime(2026, 9, 1), ObservationNumber = 1, Status = ObservationStatus.Completed,
            });
            await db.SaveChangesAsync();
        }
        await service.ClaimAsync(10, 5, Now);
        var claimed = ClaimedObservationId();

        Assert.True((await service.CompleteAsync(claimed, 5, false, Now.AddDays(3).AddHours(1))).Success);

        await using var check = factory.CreateDbContext();
        Assert.Equal(2, (await check.Observations.SingleAsync(o => o.ObservationId == claimed)).ObservationNumber);
    }

    [Fact]
    public async Task An_observation_cannot_be_completed_before_it_starts()
    {
        await service.ClaimAsync(10, 5, Now);

        var tooEarly = await service.CompleteAsync(ClaimedObservationId(), 5, false, now: Now);

        Assert.False(tooEarly.Success);
        Assert.Contains("has not started", tooEarly.Error);
    }

    [Fact]
    public async Task Closing_an_observation_that_does_not_exist_is_refused()
    {
        var result = await service.CancelAsync(observationId: 999, CancelKind.Released, "Nothing to cancel", actorObserverId: 5, actorIsAdmin: false, Now);

        Assert.False(result.Success);
    }

    // ProgramAssistant.ApplicationUserId is a foreign key to AspNetUsers, so the account
    // has to exist before an observer row can point at it.
    private void AddAccount(string id, string displayName)
    {
        using var db = factory.CreateDbContext();
        db.Users.Add(new ApplicationUser
        {
            Id = id, DisplayName = displayName,
            UserName = $"{id}@example.com", NormalizedUserName = $"{id.ToUpperInvariant()}@EXAMPLE.COM",
            Email = $"{id}@example.com", NormalizedEmail = $"{id.ToUpperInvariant()}@EXAMPLE.COM",
        });
        db.SaveChanges();
    }

    [Fact]
    public async Task The_board_marks_a_free_appointment_claimable_and_a_taken_one_mine()
    {
        var from = Now.Date;
        var to = Now.Date.AddDays(14);

        var before = await service.ListBoardAsync(5, from, to, Now);
        var row = Assert.Single(before);
        Assert.True(row.Claimable);
        Assert.Null(row.ObserverInitials);
        Assert.False(row.IsMine);
        Assert.Equal("Tutor, Test", row.TutorName);

        await service.ClaimAsync(10, 5, Now);

        var after = Assert.Single(await service.ListBoardAsync(5, from, to, Now));
        Assert.False(after.Claimable);
        Assert.True(after.IsMine);
        Assert.Equal("PO", after.ObserverInitials);
    }

    [Fact]
    public async Task The_board_shows_someone_elses_claim_as_taken_and_not_mine()
    {
        AddObserver(6, "SS");
        await service.ClaimAsync(10, 6, Now);

        var row = Assert.Single(await service.ListBoardAsync(5, Now.Date, Now.Date.AddDays(14), Now));

        Assert.False(row.Claimable);
        Assert.False(row.IsMine);
        Assert.Equal("SS", row.ObserverInitials);
        Assert.Equal("Someone is already observing this appointment.", row.Reason);
    }

    [Fact]
    public async Task The_board_flags_an_appointment_outside_saved_availability()
    {
        var availability = new AvailabilityService(factory, TestAudit.Log(factory, TimeProvider.System));
        // The appointment is on a Friday; only Monday is free.
        await availability.AddAsync(5, DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(17, 0));

        var row = Assert.Single(await service.ListBoardAsync(5, Now.Date, Now.Date.AddDays(14), Now));

        Assert.True(row.Claimable);          // availability never blocks
        Assert.False(row.FitsAvailability);  // but the page warns
    }

    [Fact]
    public async Task Initials_come_from_the_display_name_not_the_email()
    {
        AddAccount("user-3", "Jordan Blake");

        // Callers usually pass User.Identity.Name, which is the username.
        var id = await service.GetOrCreateObserverIdAsync("user-3", "user-3@example.com");

        await using var db = factory.CreateDbContext();
        var created = await db.ProgramAssistants.SingleAsync(p => p.ProgramAssistantId == id);
        Assert.Equal("JB", created.Initials);
        Assert.Equal("Jordan", created.FirstName);
    }

    [Fact]
    public async Task My_schedule_lists_scheduled_work_first_then_finished()
    {
        await service.ClaimAsync(10, 5, Now);

        // A finished observation from the old workbook: no appointment behind it.
        await using (var db = factory.CreateDbContext())
        {
            db.Tutors.Add(new Tutor { TutorId = 2, LastName = "Older", FirstName = "Entry", User = "oentry" });
            db.Observations.Add(new Observation
            {
                TutorId = 2, ProgramAssistantId = 5, SemesterId = 1,
                ObservationNumber = 1, Status = ObservationStatus.Completed,
                ScheduledDate = Now.AddDays(-20), CompletedDate = Now.AddDays(-20),
            });
            await db.SaveChangesAsync();
        }

        var mine = await service.ListMineAsync(5, Now);

        Assert.Equal(2, mine.Count);
        Assert.Equal(ObservationStatus.Scheduled, mine[0].Status);
        Assert.Equal("Tutor, Test", mine[0].TutorName);
        Assert.Equal(ObservationStatus.Completed, mine[1].Status);
        Assert.Equal("Older, Entry", mine[1].TutorName);
    }

    [Fact]
    public async Task My_schedule_shows_nobody_elses_work()
    {
        AddObserver(6, "SS");
        await service.ClaimAsync(10, 6, Now);

        Assert.Empty(await service.ListMineAsync(5, Now));
        Assert.Single(await service.ListMineAsync(6, Now));
    }

    [Fact]
    public async Task A_scheduled_observation_whose_time_has_passed_is_overdue()
    {
        await service.ClaimAsync(10, 5, Now);

        var before = await service.ListMineAsync(5, Now);
        Assert.False(before[0].IsOverdue);

        // The appointment is on day 3; look again a week later.
        var after = await service.ListMineAsync(5, Now.AddDays(7));
        Assert.True(after[0].IsOverdue);
    }

    [Fact]
    public async Task An_observation_with_no_appointment_can_still_be_cancelled()
    {
        int id;
        await using (var db = factory.CreateDbContext())
        {
            db.Tutors.Add(new Tutor { TutorId = 3, LastName = "Paper", FirstName = "Only", User = "ponly" });
            var observation = new Observation
            {
                TutorId = 3, ProgramAssistantId = 5, SemesterId = 1,
                ObservationNumber = 1, Status = ObservationStatus.Scheduled,
                ScheduledDate = Now.AddDays(2),
            };
            db.Observations.Add(observation);
            await db.SaveChangesAsync();
            id = observation.ObservationId;
        }

        var result = await service.CancelAsync(id, CancelKind.Released, "Tutor left the programme", actorObserverId: 5, actorIsAdmin: false, Now);

        Assert.True(result.Success);
        await using var check = factory.CreateDbContext();
        var cancelled = await check.Observations.SingleAsync(o => o.ObservationId == id);
        Assert.Equal(ObservationStatus.Canceled, cancelled.Status);
        Assert.Equal("Tutor left the programme", cancelled.Notes);
    }

    [Fact]
    public async Task An_observer_row_is_created_on_first_use_and_reused_after()
    {
        AddAccount("user-1", "Dana Reyes");

        var first = await service.GetOrCreateObserverIdAsync("user-1", "Dana Reyes");
        var again = await service.GetOrCreateObserverIdAsync("user-1", "Dana Reyes");

        Assert.Equal(first, again);

        await using var db = factory.CreateDbContext();
        var created = await db.ProgramAssistants.SingleAsync(p => p.ApplicationUserId == "user-1");
        Assert.Equal("DR", created.Initials);
        Assert.Equal("Dana", created.FirstName);
        Assert.Equal("Reyes", created.LastName);
    }

    [Fact]
    public async Task A_sign_in_for_an_account_that_no_longer_exists_gets_no_observer_row()
    {
        // A cookie for a deleted account, or one from another local database: no AspNetUsers row.
        // This used to fail on the ProgramAssistants -> AspNetUsers foreign key.
        var id = await service.GetOrCreateObserverIdAsync("gone-user", "ga@example.com");

        Assert.Null(id);
        await using var db = factory.CreateDbContext();
        Assert.False(await db.ProgramAssistants.AnyAsync(p => p.ApplicationUserId == "gone-user"));
    }

    [Fact]
    public async Task Clashing_initials_get_a_suffix_because_the_column_is_unique()
    {
        AddAccount("user-2", "Paula Osei");

        // ProgramAssistant 5 is "Pat Observer", initials PO.
        var id = await service.GetOrCreateObserverIdAsync("user-2", "Paula Osei");

        await using var check = factory.CreateDbContext();
        Assert.Equal("PO2", (await check.ProgramAssistants.SingleAsync(p => p.ProgramAssistantId == id)).Initials);

        await using var db = factory.CreateDbContext();
        var created = await db.ProgramAssistants.SingleAsync(p => p.ProgramAssistantId == id);
        Assert.Equal("PO2", created.Initials);
    }

    [Fact]
    public async Task A_ga_cannot_reassign_into_a_time_clash()
    {
        AddObserver(6, "SS");
        await using (var db = factory.CreateDbContext())
        {
            db.Tutors.Add(new Tutor { TutorId = 2, LastName = "Other", FirstName = "Tutor", User = "otutor" });
            db.TutoringSessions.Add(new TutoringSession
            {
                Id = 11, ExternalKey = "k11", TutorId = 2,
                StartsAt = Now.AddDays(3).AddMinutes(30), EndsAt = Now.AddDays(3).AddMinutes(90),
                Status = SessionStatus.Scheduled
            });
            await db.SaveChangesAsync();
        }

        await service.ClaimAsync(10, 5, Now);   // PA 5 takes session 10
        await service.ClaimAsync(11, 6, Now);   // PA 6 takes session 11, which overlaps it

        var result = await service.ReassignAsync(sessionId: 10, newProgramAssistantId: 6, now: Now);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task Reassigning_to_a_free_observer_moves_the_observation()
    {
        AddObserver(6, "SS");
        await service.ClaimAsync(10, 5, Now);

        var result = await service.ReassignAsync(sessionId: 10, newProgramAssistantId: 6, now: Now);

        Assert.True(result.Success);
        await using var db = factory.CreateDbContext();
        Assert.Equal(6, (await db.Observations.SingleAsync()).ProgramAssistantId);
    }

    // ---- Semester scoping ------------------------------------------------------------------

    // Tutor 1 finished both Fall 2026 observations; session 20 is in Spring 2027.
    private void SeedReturningTutorWithSpringSession()
    {
        using var db = factory.CreateDbContext();
        db.Semesters.Add(new Semester
        {
            SemesterId = 2, Name = "Spring 2027",
            StartDate = new DateTime(2027, 1, 19), EndDate = new DateTime(2027, 5, 8)
        });
        db.Observations.AddRange(
            new Observation
            {
                TutorId = 1, SemesterId = 1, ObservationNumber = 1, Status = ObservationStatus.Completed,
                ScheduledDate = new DateTime(2026, 9, 10), CompletedDate = new DateTime(2026, 9, 10)
            },
            new Observation
            {
                TutorId = 1, SemesterId = 1, ObservationNumber = 2, Status = ObservationStatus.Completed,
                ScheduledDate = new DateTime(2026, 10, 20), CompletedDate = new DateTime(2026, 10, 20)
            });
        db.TutoringSessions.Add(new TutoringSession
        {
            Id = 20, ExternalKey = "k20", TutorId = 1,
            StartsAt = new DateTime(2027, 1, 26, 10, 0, 0), EndsAt = new DateTime(2027, 1, 26, 11, 0, 0),
            Status = SessionStatus.Scheduled
        });
        db.SaveChanges();
    }

    [Fact]
    public async Task Last_semesters_observations_do_not_block_a_claim_in_the_next_semester()
    {
        SeedReturningTutorWithSpringSession();

        var result = await service.ClaimAsync(sessionId: 20, programAssistantId: 5, now: Now);

        Assert.True(result.Success, result.Error);
        await using var db = factory.CreateDbContext();
        var claim = await db.Observations.SingleAsync(o => o.TutoringSessionId == 20);
        Assert.Equal(2, claim.SemesterId);
    }

    [Fact]
    public async Task A_tutor_with_both_observations_this_semester_still_cannot_be_claimed()
    {
        SeedReturningTutorWithSpringSession();

        var result = await service.ClaimAsync(sessionId: 10, programAssistantId: 5, now: Now);

        Assert.False(result.Success);
        Assert.Equal("This tutor already has both observations.", result.Error);
    }

    [Fact]
    public async Task The_board_counts_each_sessions_own_semester()
    {
        SeedReturningTutorWithSpringSession();

        var rows = await service.ListBoardAsync(5, Now, new DateTime(2027, 2, 1), Now);

        Assert.False(rows.Single(r => r.SessionId == 10).Claimable);
        Assert.True(rows.Single(r => r.SessionId == 20).Claimable);
    }

    [Fact]
    public async Task The_board_gives_each_row_its_tutors_status_count_and_priority()
    {
        using (var db = factory.CreateDbContext())
        {
            // Tutor 1 (returning) has one observation; tutor 2 is new with none.
            db.Observations.Add(new Observation
            {
                TutorId = 1, SemesterId = 1, ObservationNumber = 1, Status = ObservationStatus.Completed,
                ScheduledDate = new DateTime(2026, 9, 10), CompletedDate = new DateTime(2026, 9, 10)
            });
            db.Tutors.Add(new Tutor { TutorId = 2, LastName = "Newer", FirstName = "Nora", User = "nnewer", Status = "New" });
            db.TutoringSessions.Add(new TutoringSession
            {
                Id = 11, ExternalKey = "k11", TutorId = 2,
                StartsAt = Now.AddDays(4), EndsAt = Now.AddDays(4).AddHours(1),
                Status = SessionStatus.Scheduled
            });
            db.SaveChanges();
        }

        var rows = await service.ListBoardAsync(5, Now.Date, Now.Date.AddDays(14), Now);

        var returning = rows.Single(r => r.SessionId == 10);
        Assert.Null(returning.TutorStatus);
        Assert.Equal(1, returning.CompletedCount);
        Assert.Equal(SessionPriority.ReturningOneObservation, returning.Priority);

        var brandNew = rows.Single(r => r.SessionId == 11);
        Assert.Equal("New", brandNew.TutorStatus);
        Assert.Equal(0, brandNew.CompletedCount);
        Assert.Equal(SessionPriority.NewNoObservations, brandNew.Priority);
    }

    [Fact]
    public async Task The_board_counts_and_prioritises_within_each_sessions_own_semester()
    {
        SeedReturningTutorWithSpringSession();

        var rows = await service.ListBoardAsync(5, Now, new DateTime(2027, 2, 1), Now);

        // Both Fall observations count for the Fall appointment, none of them for the Spring one.
        var fall = rows.Single(r => r.SessionId == 10);
        Assert.Equal(2, fall.CompletedCount);
        Assert.Equal(SessionPriority.Last, fall.Priority);

        var spring = rows.Single(r => r.SessionId == 20);
        Assert.Equal(0, spring.CompletedCount);
        Assert.Equal(SessionPriority.ReturningNoObservations, spring.Priority);
    }

    // ---- Cancel kinds and "up for grabs" ----------------------------------------------------

    private Task<List<SessionRow>> BoardAsync(int observerId, DateTime? now = null) =>
        service.ListBoardAsync(observerId, Now.Date, Now.Date.AddDays(14), now ?? Now);

    [Fact]
    public async Task Releasing_keeps_the_appointment_and_puts_it_up_for_grabs()
    {
        await service.ClaimAsync(10, 5, Now);
        AddObserver(6, "SS");

        var released = await service.CancelAsync(ClaimedObservationId(), CancelKind.Released, "Class moved", actorObserverId: 5, actorIsAdmin: false, Now);
        Assert.True(released.Success, released.Error);

        await using (var db = factory.CreateDbContext())
        {
            Assert.Equal(SessionStatus.Scheduled, (await db.TutoringSessions.SingleAsync(s => s.Id == 10)).Status);
        }

        var row = Assert.Single(await BoardAsync(observerId: 6));
        Assert.True(row.Claimable);
        Assert.True(row.UpForGrabs);
        Assert.Equal("PO", row.ReleasedByInitials);
        Assert.Null(row.ObserverInitials);

        // Someone else picks it up, and it is an ordinary claimed appointment again.
        Assert.True((await service.ClaimAsync(10, 6, Now)).Success);

        var after = Assert.Single(await BoardAsync(observerId: 6));
        Assert.False(after.UpForGrabs);
        Assert.Null(after.ReleasedByInitials);
        Assert.True(after.IsMine);
    }

    [Fact]
    public async Task An_appointment_nobody_released_is_free_but_not_up_for_grabs()
    {
        var row = Assert.Single(await BoardAsync(observerId: 5));

        Assert.True(row.Claimable);
        Assert.False(row.UpForGrabs);
        Assert.Null(row.ReleasedByInitials);
    }

    [Fact]
    public async Task Marking_the_appointment_cancelled_takes_it_off_the_board_for_everyone()
    {
        await service.ClaimAsync(10, 5, Now);
        AddObserver(6, "SS");

        var result = await service.CancelAsync(ClaimedObservationId(), CancelKind.AppointmentCancelled, reason: null, actorObserverId: 5, actorIsAdmin: false, Now);
        Assert.True(result.Success, result.Error);

        await using (var db = factory.CreateDbContext())
        {
            Assert.Equal(SessionStatus.Canceled, (await db.TutoringSessions.SingleAsync(s => s.Id == 10)).Status);
            var observation = await db.Observations.SingleAsync();
            Assert.Equal(ObservationStatus.Canceled, observation.Status);
            Assert.Null(observation.ObservationNumber);
            // No reason is needed for this kind; the default says what happened.
            Assert.Equal(SchedulingService.AppointmentCancelledReason, observation.Notes);
        }

        var row = Assert.Single(await BoardAsync(observerId: 6));
        Assert.False(row.Claimable);
        Assert.Equal("This appointment was cancelled.", row.Reason);
        Assert.False(row.UpForGrabs);

        var claim = await service.ClaimAsync(10, 6, Now);
        Assert.False(claim.Success);
    }

    [Fact]
    public async Task A_reason_given_for_a_cancelled_appointment_is_kept()
    {
        await service.ClaimAsync(10, 5, Now);

        await service.CancelAsync(ClaimedObservationId(), CancelKind.AppointmentCancelled, "Student withdrew", actorObserverId: 5, actorIsAdmin: false, Now);

        await using var db = factory.CreateDbContext();
        Assert.Equal("Student withdrew", (await db.Observations.SingleAsync()).Notes);
    }

    [Fact]
    public async Task Another_pa_cannot_cancel_someone_elses_observation()
    {
        await service.ClaimAsync(10, 5, Now);
        AddObserver(6, "SS");

        var result = await service.CancelAsync(ClaimedObservationId(), CancelKind.Released, "Not mine", actorObserverId: 6, actorIsAdmin: false, Now);

        Assert.False(result.Success);
        Assert.Equal("You can only cancel your own observations.", result.Error);
        await using var db = factory.CreateDbContext();
        Assert.Equal(ObservationStatus.Scheduled, (await db.Observations.SingleAsync()).Status);
    }

    [Theory]
    [InlineData(CancelKind.Released)]
    [InlineData(CancelKind.AppointmentCancelled)]
    public async Task A_ga_or_dept_head_can_cancel_anyones_observation(CancelKind kind)
    {
        await service.ClaimAsync(10, 5, Now);
        AddObserver(6, "SS");

        var result = await service.CancelAsync(ClaimedObservationId(), kind, "Observer is out sick", actorObserverId: 6, actorIsAdmin: true, Now);

        Assert.True(result.Success, result.Error);
        await using var db = factory.CreateDbContext();
        Assert.Equal(ObservationStatus.Canceled, (await db.Observations.SingleAsync()).Status);
    }

    [Fact]
    public async Task Workbook_history_can_be_marked_appointment_cancelled_with_no_appointment_to_change()
    {
        int id;
        await using (var db = factory.CreateDbContext())
        {
            db.Tutors.Add(new Tutor { TutorId = 3, LastName = "Paper", FirstName = "Only", User = "ponly" });
            var observation = new Observation
            {
                TutorId = 3, ProgramAssistantId = 5, SemesterId = 1,
                Status = ObservationStatus.Scheduled, ScheduledDate = Now.AddDays(2),
            };
            db.Observations.Add(observation);
            await db.SaveChangesAsync();
            id = observation.ObservationId;
        }

        var result = await service.CancelAsync(id, CancelKind.AppointmentCancelled, reason: null, actorObserverId: 5, actorIsAdmin: false, Now);

        Assert.True(result.Success, result.Error);
        await using var check = factory.CreateDbContext();
        Assert.Equal(ObservationStatus.Canceled, (await check.Observations.SingleAsync(o => o.ObservationId == id)).Status);
        // The one imported appointment belongs to someone else and is untouched.
        Assert.Equal(SessionStatus.Scheduled, (await check.TutoringSessions.SingleAsync()).Status);
    }

    [Fact]
    public async Task A_released_appointment_whose_time_has_passed_is_not_up_for_grabs()
    {
        await service.ClaimAsync(10, 5, Now);
        await service.CancelAsync(ClaimedObservationId(), CancelKind.Released, "Class moved", actorObserverId: 5, actorIsAdmin: false, Now);

        // The appointment is on day 3; look again on day 4.
        var row = Assert.Single(await BoardAsync(observerId: 5, now: Now.AddDays(4)));

        Assert.False(row.UpForGrabs);
        Assert.False(row.Claimable);
    }

    [Fact]
    public async Task The_latest_release_names_who_released_it()
    {
        AddObserver(6, "SS");
        await service.ClaimAsync(10, 5, Now);
        await service.CancelAsync(ClaimedObservationId(), CancelKind.Released, "Class moved", actorObserverId: 5, actorIsAdmin: false, Now);
        await service.ClaimAsync(10, 6, Now);
        await service.CancelAsync(ClaimedObservationId(), CancelKind.Released, "Double booked", actorObserverId: 6, actorIsAdmin: false, Now);

        var row = Assert.Single(await BoardAsync(observerId: 5));

        Assert.True(row.UpForGrabs);
        Assert.Equal("SS", row.ReleasedByInitials);
    }

    [Fact]
    public async Task My_schedule_says_which_kind_of_cancellation_it_was()
    {
        await using (var db = factory.CreateDbContext())
        {
            db.Tutors.Add(new Tutor { TutorId = 2, LastName = "Other", FirstName = "Olive", User = "oother" });
            db.TutoringSessions.Add(new TutoringSession
            {
                Id = 11, ExternalKey = "k11", TutorId = 2,
                StartsAt = Now.AddDays(4), EndsAt = Now.AddDays(4).AddHours(1),
                Status = SessionStatus.Scheduled
            });
            await db.SaveChangesAsync();
        }

        await service.ClaimAsync(10, 5, Now);
        await service.CancelAsync(ClaimedObservationId(), CancelKind.Released, "Class moved", actorObserverId: 5, actorIsAdmin: false, Now);
        await service.ClaimAsync(11, 5, Now);
        await service.CancelAsync(ClaimedObservationId(), CancelKind.AppointmentCancelled, reason: null, actorObserverId: 5, actorIsAdmin: false, Now);

        var mine = await service.ListMineAsync(5, Now);

        Assert.False(mine.Single(r => r.TutorName == "Tutor, Test").AppointmentCancelled);
        Assert.True(mine.Single(r => r.TutorName == "Other, Olive").AppointmentCancelled);
    }
}
