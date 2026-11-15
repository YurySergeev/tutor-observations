using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Audit;

namespace TutorObservations.Tests.Audit;

public class AuditLogTests : IDisposable
{
    // 10:00 UTC is 5:00 AM in the test zone, five hours behind UTC all year.
    private static readonly DateTimeOffset Now = new(2026, 11, 14, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Eastern =
        TimeZoneInfo.CreateCustomTimeZone("Test-0500", TimeSpan.FromHours(-5), "Test-0500", "Test-0500");

    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestDbFactory factory;
    private readonly FakeTimeProvider clock = new(Now);
    private readonly FixedCurrentUser user = new(TestAudit.Pa, ipAddress: "203.0.113.7");
    private readonly AuditLog log;

    public AuditLogTests()
    {
        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        clock.SetLocalTimeZone(Eastern);
        log = new AuditLog(factory, clock, user);

        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        connection.Dispose();
        GC.SuppressFinalize(this);
    }

    private static AuditRecord Record(string action = AuditActions.TutorEdit, string summary = "Edited Adamou, Zara",
        AuditOutcome outcome = AuditOutcome.Succeeded, string? entityType = "Tutor", string? entityId = "1", object? details = null) =>
        new(action, summary, outcome, entityType, entityId, details);

    [Fact]
    public async Task An_entry_added_with_a_change_is_saved_with_it()
    {
        await using (var db = factory.CreateDbContext())
        {
            db.Semesters.Add(new Semester { Name = "Fall 2026", StartDate = new DateTime(2026, 8, 24), EndDate = new DateTime(2026, 12, 12) });
            await log.AddAsync(db, Record(AuditActions.SemesterCreate, "Created Fall 2026", entityType: "Semester", entityId: null));
            await db.SaveChangesAsync();
        }

        var entry = Assert.Single(TestAudit.Entries(factory));
        Assert.Equal(AuditActions.SemesterCreate, entry.Action);
        Assert.Equal("pa@example.com", entry.UserName);
        Assert.Equal("user-pa", entry.UserId);
        Assert.Equal(Roles.ProgramAssistant, entry.Role);
        Assert.Equal(AuditOutcome.Succeeded, entry.Outcome);
        Assert.Equal(Now.UtcDateTime, entry.OccurredAt);
    }

    [Fact]
    public async Task An_entry_for_a_change_that_is_never_saved_is_never_written()
    {
        await using (var db = factory.CreateDbContext())
        {
            db.Semesters.Add(new Semester { Name = "Fall 2026" });
            await log.AddAsync(db, Record());
            // No SaveChanges: the change failed or was abandoned.
        }

        Assert.Empty(TestAudit.Entries(factory));
    }

    [Fact]
    public async Task A_failed_save_takes_its_entry_with_it()
    {
        await using (var db = factory.CreateDbContext())
        {
            db.Semesters.Add(new Semester { Name = "Fall 2026" });
            await db.SaveChangesAsync();
        }

        await using (var db = factory.CreateDbContext())
        {
            // Semester names are unique, so this save fails.
            db.Semesters.Add(new Semester { Name = "Fall 2026" });
            await log.AddAsync(db, Record(AuditActions.SemesterCreate, "Created Fall 2026"));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }

        Assert.Empty(TestAudit.Entries(factory));
    }

    [Fact]
    public async Task Record_writes_straight_away()
    {
        await log.RecordAsync(Record(AuditActions.ReportDownload, "Downloaded tutor progress", entityType: null, entityId: null));

        Assert.Equal(AuditActions.ReportDownload, Assert.Single(TestAudit.Entries(factory)).Action);
    }

    [Fact]
    public async Task A_refusal_is_recorded_with_the_reason()
    {
        await log.RecordAsync(Record(AuditActions.ObservationClaim, "Someone is already observing this appointment.",
            AuditOutcome.Refused, "TutoringSession", "10"));

        var entry = Assert.Single(TestAudit.Entries(factory));
        Assert.Equal(AuditOutcome.Refused, entry.Outcome);
        Assert.Equal("Someone is already observing this appointment.", entry.Summary);
    }

    [Fact]
    public async Task An_action_that_is_not_in_the_catalogue_is_refused()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => log.RecordAsync(Record("observation.teleport")));
        Assert.Empty(TestAudit.Entries(factory));
    }

    [Fact]
    public async Task The_ip_address_is_kept_for_account_events_only()
    {
        await log.RecordAsync(Record(AuditActions.SignIn, "Signed in", entityType: null, entityId: null));
        await log.RecordAsync(Record(AuditActions.ObservationClaim, "Claimed Adamou, Zara"));

        var entries = TestAudit.Entries(factory);
        Assert.Equal("203.0.113.7", entries[0].IpAddress);
        Assert.Null(entries[1].IpAddress);
    }

    [Fact]
    public async Task A_given_actor_is_used_instead_of_the_signed_in_user()
    {
        await log.RecordAsync(Record(AuditActions.SignInFailed, "Wrong password", AuditOutcome.Refused, null, null),
            AuditActor.Anonymous("  someone@example.com "));
        await log.RecordAsync(Record(AuditActions.WorkbookImport, "Imported the workbook", entityType: null, entityId: null),
            AuditActor.CommandLine);

        var entries = TestAudit.Entries(factory);
        Assert.Equal("someone@example.com", entries[0].UserName);
        Assert.Null(entries[0].UserId);
        Assert.Equal("command line", entries[1].UserName);
        Assert.Null(entries[1].Role);
    }

    [Fact]
    public async Task Who_did_it_is_stored_as_it_was_at_the_time()
    {
        await log.RecordAsync(Record());
        // The same account later becomes a GA under a new email.
        user.Actor = new AuditActor("user-pa", "renamed@example.com", Roles.GraduateAssistant);
        await log.RecordAsync(Record());

        var entries = TestAudit.Entries(factory);
        Assert.Equal(("pa@example.com", Roles.ProgramAssistant), (entries[0].UserName, entries[0].Role));
        Assert.Equal(("renamed@example.com", Roles.GraduateAssistant), (entries[1].UserName, entries[1].Role));
    }

    [Fact]
    public async Task A_long_summary_is_shortened_to_fit()
    {
        await log.RecordAsync(Record(summary: new string('x', 800)));

        var summary = Assert.Single(TestAudit.Entries(factory)).Summary;
        Assert.Equal(500, summary.Length);
        Assert.EndsWith("…", summary);
    }

    [Fact]
    public async Task Details_are_stored_as_json_without_forbidden_fields()
    {
        await log.RecordAsync(Record(details: new { From = "Status: New", To = "Status: PA", Password = "hunter2" }));

        var details = Assert.Single(TestAudit.Entries(factory)).Details;
        Assert.Equal("""{"From":"Status: New","To":"Status: PA"}""", details);
    }

    // ---- Search ------------------------------------------------------------------------------

    private async Task SeedAsync()
    {
        // A clock of its own, set to each moment in turn (a fake clock only moves forward).
        var seedClock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));
        var seedLog = new AuditLog(factory, seedClock, user);

        async Task At(DateTimeOffset when, AuditActor who, AuditRecord record)
        {
            seedClock.SetUtcNow(when);
            await seedLog.RecordAsync(record, who);
        }

        var day = new DateTimeOffset(2026, 11, 10, 15, 0, 0, TimeSpan.Zero); // 10 Nov, 10:00 AM local
        await At(day, TestAudit.Pa, Record(AuditActions.ObservationClaim, "Claimed Adamou, Zara", entityType: "Observation", entityId: "41"));
        await At(day.AddHours(1), TestAudit.Pa, Record(AuditActions.ObservationRelease, "Released Adamou, Zara", entityType: "Observation", entityId: "41"));
        await At(day.AddHours(2), TestAudit.Ga, Record(AuditActions.TutorEdit, "Edited Okafor, Dami", entityType: "Tutor", entityId: "7"));
        await At(day.AddDays(1), TestAudit.Ga, Record(AuditActions.ObservationClaim, "Someone is already observing this appointment.",
            AuditOutcome.Refused, "TutoringSession", "10"));
        // 11:30 PM local on 12 Nov is already 13 Nov in UTC.
        await At(new DateTimeOffset(2026, 11, 13, 4, 30, 0, TimeSpan.Zero), TestAudit.Pa,
            Record(AuditActions.SignIn, "Signed in, 50% sure", entityType: null, entityId: null));
    }

    private async Task<string[]> Find(AuditQuery query) =>
        (await log.SearchAsync(query)).Items.Select(e => e.Summary).ToArray();

    [Fact]
    public async Task Search_lists_newest_first()
    {
        await SeedAsync();

        var page = await log.SearchAsync(new AuditQuery());

        Assert.Equal(5, page.Total);
        Assert.Equal("Signed in, 50% sure", page.Items[0].Summary);
        Assert.Equal("Claimed Adamou, Zara", page.Items[^1].Summary);
    }

    [Fact]
    public async Task Search_filters_by_user_action_area_outcome_and_entity()
    {
        await SeedAsync();

        Assert.Equal(3, (await Find(new AuditQuery(UserName: "pa@example.com"))).Length);
        Assert.Equal(2, (await Find(new AuditQuery(Action: AuditActions.ObservationClaim))).Length);
        Assert.Equal(3, (await Find(new AuditQuery(Area: "Scheduling"))).Length);
        Assert.Equal(["Someone is already observing this appointment."], await Find(new AuditQuery(Outcome: AuditOutcome.Refused)));
        Assert.Equal(["Released Adamou, Zara", "Claimed Adamou, Zara"], await Find(new AuditQuery(EntityType: "Observation", EntityId: "41")));
        // An exact action wins over its area.
        Assert.Equal(["Edited Okafor, Dami"], await Find(new AuditQuery(Area: "Scheduling", Action: AuditActions.TutorEdit)));
    }

    [Fact]
    public async Task Search_by_date_uses_local_days()
    {
        await SeedAsync();

        Assert.Equal(3, (await Find(new AuditQuery(From: new DateTime(2026, 11, 10), To: new DateTime(2026, 11, 10)))).Length);
        // Signed in at 11:30 PM local on the 12th: the 12th, not the 13th.
        Assert.Equal(["Signed in, 50% sure"], await Find(new AuditQuery(From: new DateTime(2026, 11, 12), To: new DateTime(2026, 11, 12))));
        Assert.Empty(await Find(new AuditQuery(From: new DateTime(2026, 11, 13))));
    }

    [Fact]
    public async Task Search_text_matches_part_of_the_summary_in_any_case_and_literally()
    {
        await SeedAsync();

        Assert.Equal(2, (await Find(new AuditQuery(Text: "adamou"))).Length);
        Assert.Equal(["Signed in, 50% sure"], await Find(new AuditQuery(Text: "50%")));
        Assert.Empty(await Find(new AuditQuery(Text: "5_%")));
    }

    [Fact]
    public async Task Search_pages_through_the_results()
    {
        await SeedAsync();

        var first = await log.SearchAsync(new AuditQuery(PageSize: 2));
        var third = await log.SearchAsync(new AuditQuery(Page: 3, PageSize: 2));

        Assert.Equal(3, first.PageCount);
        Assert.Equal(2, first.Items.Count);
        Assert.Equal("Claimed Adamou, Zara", Assert.Single(third.Items).Summary);
    }

    [Fact]
    public async Task Everyone_in_the_log_is_listed_once_for_the_user_filter()
    {
        await SeedAsync();

        Assert.Equal(["ga@example.com", "pa@example.com"], await log.ListUserNamesAsync());
    }

    [Fact]
    public async Task Each_observation_is_matched_to_its_tutor_for_linking()
    {
        int observationId;
        await using (var db = factory.CreateDbContext())
        {
            db.Tutors.Add(new Tutor { TutorId = 7, LastName = "Okafor", FirstName = "Dami", User = "dokafor1" });
            var observation = new Observation { TutorId = 7, Status = ObservationStatus.Scheduled };
            db.Observations.Add(observation);
            await db.SaveChangesAsync();
            observationId = observation.ObservationId;
        }

        var tutors = await log.ObservationTutorsAsync([observationId.ToString(), "999", "not a number", null]);

        Assert.Equal(new Dictionary<string, int> { [observationId.ToString()] = 7 }, tutors);
        Assert.Empty(await log.ObservationTutorsAsync([]));
    }

    [Fact]
    public void Times_are_shown_in_local_time()
    {
        Assert.Equal(new DateTime(2026, 11, 14, 5, 0, 0), log.ToLocal(Now.UtcDateTime));
    }
}
