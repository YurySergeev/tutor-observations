using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using TutorObservations.Tests.Audit;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Tests.Tracking;

public sealed class ObservationCalendarTests : IDisposable
{
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly DbContextOptions<ApplicationDbContext> options;
    private readonly TrackingService service;

    public ObservationCalendarTests()
    {
        connection.Open();
        options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        using var db = new ApplicationDbContext(options);
        db.Database.EnsureCreated();
        db.Semesters.Add(new Semester { Name = "Fall 2026", StartDate = new(2026, 8, 24), EndDate = new(2026, 12, 12) });
        db.SaveChanges();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 10, 22, 12, 0, 0, TimeSpan.Zero));
        clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        var dbFactory = new Factory(options);
        service = new TrackingService(dbFactory, clock, new SemesterService(dbFactory, clock, TestAudit.Log(dbFactory, clock)), TestAudit.Log(dbFactory, clock), new FixedCurrentUser(TestAudit.Ga));
    }

    public void Dispose() => connection.Dispose();
    private ApplicationDbContext Db() => new(options);
    private static Tutor Tutor(string username = "calendar-tutor") => new() { User = username, FirstName = "Alex", LastName = "Example" };

    [Fact]
    public async Task Completed_observation_moves_to_actual_date_without_a_duplicate()
    {
        await using (var db = Db())
        {
            db.Observations.Add(new Observation
            {
                Tutor = Tutor(), Status = ObservationStatus.Completed, ObservationNumber = 1,
                ScheduledDate = new(2026, 9, 30, 14, 0, 0), CompletedDate = new(2026, 10, 2),
                Location = new Location { Name = "Original room" },
                Form = new ObservationForm
                {
                    ObservedAt = new(2026, 10, 2, 15, 30, 0), ObserverName = "Example PA", Location = "Actual room",
                },
            });
            await db.SaveChangesAsync();
        }

        var october = await service.GetCalendarEventsAsync(new(2026, 10, 1), new(2026, 11, 1));
        var entry = Assert.Single(october);
        Assert.Equal(new DateTime(2026, 10, 2, 15, 30, 0), entry.Date);
        Assert.Equal("Example, Alex", entry.TutorName);
        Assert.Equal("Example PA", entry.Observer);
        Assert.Equal("Actual room", entry.Location);
        Assert.Equal(ObservationStatus.Completed, entry.Status);
        Assert.Empty(await service.GetCalendarEventsAsync(new(2026, 9, 1), new(2026, 10, 1)));
    }

    [Fact]
    public async Task Calendar_preserves_attempt_statuses_and_optional_assignments()
    {
        await using (var db = Db())
        {
            var tutor = Tutor();
            db.Observations.AddRange(
                new Observation { Tutor = tutor, ScheduledDate = new(2026, 10, 23, 10, 0, 0), Status = ObservationStatus.Scheduled,
                    ProgramAssistant = new ProgramAssistant { Initials = "PA" } },
                new Observation { Tutor = tutor, ScheduledDate = new(2026, 10, 23, 11, 0, 0), Status = ObservationStatus.Canceled },
                new Observation { Tutor = tutor, ScheduledDate = new(2026, 10, 23, 12, 0, 0), Status = ObservationStatus.NoShow });
            await db.SaveChangesAsync();
        }

        var entries = await service.GetCalendarEventsAsync(new(2026, 10, 23), new(2026, 10, 24));
        Assert.Equal(new[] { ObservationStatus.Scheduled, ObservationStatus.Canceled, ObservationStatus.NoShow }, entries.Select(e => e.Status));
        Assert.Equal("PA", entries[0].Observer);
        Assert.Equal("Unassigned", entries[1].Observer);
        Assert.All(entries, e => Assert.Equal("Not specified", e.Location));
        await using var check = Db();
        Assert.Equal(3, await check.Observations.CountAsync());
    }

    [Fact]
    public async Task Range_is_start_inclusive_end_exclusive_and_includes_historical_semesters()
    {
        await using (var db = Db())
        {
            var tutor = Tutor();
            var oldSemester = new Semester { Name = "Fall 2025", StartDate = new(2025, 8, 25), EndDate = new(2025, 12, 12) };
            db.Observations.AddRange(
                new Observation { Tutor = tutor, Semester = oldSemester, ScheduledDate = new(2025, 10, 1) },
                new Observation { Tutor = tutor, Semester = oldSemester, ScheduledDate = new(2025, 10, 31, 23, 59, 59) },
                new Observation { Tutor = tutor, Semester = oldSemester, ScheduledDate = new(2025, 11, 1) },
                new Observation { Tutor = tutor, Status = ObservationStatus.Completed });
            await db.SaveChangesAsync();
        }

        var entries = await service.GetCalendarEventsAsync(new(2025, 10, 1), new(2025, 11, 1));
        Assert.Equal(2, entries.Count);
        Assert.All(entries, e => Assert.Equal("Fall 2025", e.Semester));
    }

    [Fact]
    public async Task Grid_edits_and_form_submission_automatically_appear_on_the_next_calendar_read()
    {
        var row = new TutorRow { FirstName = "Alex", LastName = "Example", User = "auto-calendar", Observ1 = new(2026, 10, 5) };
        await service.AddTutorAsync(row);
        var entries = await service.GetCalendarEventsAsync(new(2026, 10, 1), new(2026, 11, 1));
        Assert.Equal(new DateTime(2026, 10, 5), Assert.Single(entries).Date);

        var tabs = await service.ListFormTabsAsync(row.Id);
        var loaded = await service.LoadFormAsync(row.Id, tabs.Tabs[0].ObservationId); // Observation 1, from the grid date
        loaded.Form.ObservedAt = new(2026, 10, 6, 13, 0, 0);
        await service.SaveFormAsync(row.Id, loaded.ObservationId, loaded.Form, FormStatus.Submitted, "test-observer", "Example PA", null);

        var refreshed = Assert.Single(await service.GetCalendarEventsAsync(new(2026, 10, 1), new(2026, 11, 1)));
        Assert.Equal(new DateTime(2026, 10, 6, 13, 0, 0), refreshed.Date);
        Assert.Equal(entries[0].ObservationId, refreshed.ObservationId);
    }

    [Fact]
    public async Task Legacy_completed_records_fall_back_to_the_form_date_then_scheduled_date()
    {
        await using (var db = Db())
        {
            var tutor = Tutor();
            db.Observations.AddRange(
                new Observation { Tutor = tutor, Status = ObservationStatus.Completed, ScheduledDate = new(2026, 9, 1),
                    Form = new ObservationForm { ObservedAt = new(2026, 10, 10, 10, 0, 0) } },
                new Observation { Tutor = tutor, Status = ObservationStatus.Completed, ScheduledDate = new(2026, 10, 11) },
                new Observation { Tutor = tutor, Status = ObservationStatus.Completed, CompletedDate = new(2026, 10, 12),
                    Form = new ObservationForm { ObservedAt = new(2026, 10, 9, 9, 0, 0) } });
            await db.SaveChangesAsync();
        }

        var entries = await service.GetCalendarEventsAsync(new(2026, 10, 1), new(2026, 11, 1));
        Assert.Equal(new[] { new DateTime(2026, 10, 10, 10, 0, 0), new DateTime(2026, 10, 11), new DateTime(2026, 10, 12) }, entries.Select(e => e.Date));
    }

    [Fact]
    public async Task Name_tint_uses_dated_completions_in_the_entry_semester_outside_the_visible_month()
    {
        await using (var db = Db())
        {
            var tutor = Tutor();
            var semester = await db.Semesters.SingleAsync();
            var oldSemester = new Semester { Name = "Spring 2026", StartDate = new(2026, 1, 1), EndDate = new(2026, 5, 1) };
            db.Observations.AddRange(
                new Observation { Tutor = tutor, Semester = semester, ScheduledDate = new(2026, 10, 23) },
                new Observation { Tutor = tutor, Semester = semester, Status = ObservationStatus.Completed,
                    ObservationNumber = 1, CompletedDate = new(2026, 9, 1) },
                new Observation { Tutor = tutor, Semester = oldSemester, Status = ObservationStatus.Completed,
                    ObservationNumber = 2, CompletedDate = new(2026, 3, 1) },
                new Observation { Tutor = tutor, Semester = semester, Status = ObservationStatus.Canceled,
                    CompletedDate = new(2026, 9, 3) },
                new Observation { Tutor = tutor, Semester = semester, Status = ObservationStatus.Completed,
                    ObservationNumber = 2 });
            await db.SaveChangesAsync();
        }

        var entry = Assert.Single(await service.GetCalendarEventsAsync(new(2026, 10, 1), new(2026, 11, 1)));
        Assert.Equal(1, entry.CompletedObservationCount);
        Assert.Equal(TutorProgressAppearance.For(null, 1), entry.NameAppearance);

        await using (var db = Db())
        {
            var second = await db.Observations.SingleAsync(o => o.Status == ObservationStatus.Completed &&
                o.ObservationNumber == 2 && o.CompletedDate == null);
            second.CompletedDate = new(2026, 9, 4);
            await db.SaveChangesAsync();
        }
        var complete = Assert.Single(await service.GetCalendarEventsAsync(new(2026, 10, 1), new(2026, 11, 1)));
        Assert.Equal(2, complete.CompletedObservationCount);
        Assert.Equal(TutorProgressAppearance.For(null, 2), complete.NameAppearance);

        await using (var db = Db())
        {
            var tutor = await db.Tutors.SingleAsync();
            tutor.Status = "PA";
            await db.SaveChangesAsync();
        }
        var refreshed = Assert.Single(await service.GetCalendarEventsAsync(new(2026, 10, 1), new(2026, 11, 1)));
        Assert.Equal("PA", refreshed.TutorStatus);
        Assert.Equal(TutorProgressAppearance.For("PA", 1), refreshed.NameAppearance);
    }

    // One appointment on 27 Oct (the clock says 22 Oct) with a cancelled observation on it.
    private async Task SeedCancelledClaimAsync(string sessionStatus, DateTime? startsAt = null, bool reclaimed = false)
    {
        var start = startsAt ?? new DateTime(2026, 10, 27, 10, 0, 0);
        await using var db = Db();
        var tutor = Tutor();
        db.Tutors.Add(tutor);
        await db.SaveChangesAsync();

        var session = new TutoringSession
        {
            ExternalKey = "k1", TutorId = tutor.TutorId, StartsAt = start, EndsAt = start.AddHours(1), Status = sessionStatus,
        };
        db.Observations.Add(new Observation
        {
            Tutor = tutor, TutoringSession = session, ScheduledDate = start, Status = ObservationStatus.Canceled,
            Notes = "Class moved", ProgramAssistant = new ProgramAssistant { Initials = "PO" },
        });
        if (reclaimed)
        {
            db.Observations.Add(new Observation
            {
                Tutor = tutor, TutoringSession = session, ScheduledDate = start, Status = ObservationStatus.Scheduled,
                ProgramAssistant = new ProgramAssistant { Initials = "SS" },
            });
        }
        await db.SaveChangesAsync();
    }

    private async Task<ObservationCalendarEntry> CancelledEntryAsync() =>
        (await service.GetCalendarEventsAsync(new(2026, 10, 1), new(2026, 11, 1)))
        .Single(e => e.Status == ObservationStatus.Canceled);

    [Fact]
    public async Task A_released_claim_nobody_has_picked_up_is_up_for_grabs()
    {
        await SeedCancelledClaimAsync(SessionStatus.Scheduled);

        var entry = await CancelledEntryAsync();

        Assert.True(entry.UpForGrabs);
        Assert.False(entry.AppointmentCancelled);
        Assert.Equal("Released · up for grabs", entry.StatusLabel);
        Assert.Equal("Class moved", entry.Notes);
        Assert.NotNull(entry.ProgramAssistantId);
    }

    [Fact]
    public async Task A_released_claim_someone_else_took_is_just_released()
    {
        await SeedCancelledClaimAsync(SessionStatus.Scheduled, reclaimed: true);

        var entry = await CancelledEntryAsync();

        Assert.False(entry.UpForGrabs);
        Assert.False(entry.AppointmentCancelled);
        Assert.Equal("Released", entry.StatusLabel);
    }

    [Fact]
    public async Task A_released_claim_whose_time_has_passed_is_just_released()
    {
        await SeedCancelledClaimAsync(SessionStatus.Scheduled, startsAt: new DateTime(2026, 10, 20, 10, 0, 0));

        var entry = await CancelledEntryAsync();

        Assert.False(entry.UpForGrabs);
        Assert.Equal("Released", entry.StatusLabel);
    }

    [Fact]
    public async Task A_cancelled_appointment_is_labelled_as_one_and_is_not_up_for_grabs()
    {
        await SeedCancelledClaimAsync(SessionStatus.Canceled);

        var entry = await CancelledEntryAsync();

        Assert.True(entry.AppointmentCancelled);
        Assert.False(entry.UpForGrabs);
        Assert.Equal("Appointment cancelled", entry.StatusLabel);
    }

    [Fact]
    public async Task A_cancelled_observation_with_no_appointment_keeps_the_plain_label()
    {
        await using (var db = Db())
        {
            db.Observations.Add(new Observation
            {
                Tutor = Tutor(), ScheduledDate = new(2026, 10, 27, 10, 0, 0), Status = ObservationStatus.Canceled,
            });
            await db.SaveChangesAsync();
        }

        var entry = await CancelledEntryAsync();

        Assert.False(entry.HasAppointment);
        Assert.False(entry.UpForGrabs);
        Assert.Equal("Canceled", entry.StatusLabel);
    }

    private sealed class Factory(DbContextOptions<ApplicationDbContext> options) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => new(options);
    }
}
