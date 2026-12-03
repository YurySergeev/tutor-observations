using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using TutorObservations.DemoData;
using TutorObservations.Tests.Audit;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Audit;
using TutorObservations.Web.Data.Scheduling;
using TutorObservations.Web.Data.Statistics;
using TutorObservations.Web.Data.Tracking;
using Xunit.Abstractions;

namespace TutorObservations.Tests.Import;

// The whole demo site: it must follow the app's rules (numbering, 14 days apart, one live claim per
// tutor), and once written the app's own services must read it: rosters, statistics, Find a Session.
public sealed class DemoSiteTests(ITestOutputHelper output) : IAsyncLifetime
{
    private static readonly DateTime Today = new(2026, 12, 1);
    private static readonly DemoSiteOptions Options = new(2026, Today, DemoOptions.DefaultStart, DemoOptions.DefaultEnd);
    private const string Password = "Demo-Password-123";

    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly DemoSite site = DemoSite.Create(Options);
    private ServiceProvider services = null!;
    private TestDbFactory factory = null!;

    public async Task InitializeAsync()
    {
        await connection.OpenAsync();
        services = DemoSiteServices.Create(o => o.UseSqlite(connection));
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
        }

        // What the app's startup creates: the roles, and here one GA.
        await using var scope = services.CreateAsyncScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in Roles.All)
        {
            await roles.CreateAsync(new IdentityRole(role));
        }
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var ga = new ApplicationUser { UserName = "ga@example.com", Email = "ga@example.com", DisplayName = "Grad Assistant Test", EmailConfirmed = true };
        Assert.True((await users.CreateAsync(ga, "Ga-Password-123")).Succeeded);
        await users.AddToRoleAsync(ga, Roles.GraduateAssistant);
    }

    public async Task DisposeAsync()
    {
        await services.DisposeAsync();
        await connection.DisposeAsync();
    }

    private async Task<DemoSiteResult> WriteAsync(DemoSite? which = null, bool replace = false, bool dryRun = false, string password = Password)
    {
        await using var scope = services.CreateAsyncScope();
        var writer = new DemoSiteWriter(
            scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            TimeZoneInfo.Utc);
        return await writer.WriteAsync(which ?? site, password, replace, dryRun);
    }

    [Fact]
    public void Same_options_give_the_same_site()
    {
        static string Print(DemoSite s) => string.Join("\n",
            s.Observations.Select(o => $"{o.Tutor.User}|{o.StartsAt:O}|{o.Status}|{o.Number}|{o.Observer.Initials}|{o.Session?.Id}|{o.Form?.DidWell}|{o.Form?.Corrections.Count}")
                .Concat(s.Sessions.Select(x => $"{x.Id}|{x.Tutor.User}|{x.StartsAt:O}|{x.Canceled}|{x.InDatabase}")));

        Assert.Equal(Print(site), Print(DemoSite.Create(Options)));
        Assert.NotEqual(Print(site), Print(DemoSite.Create(Options with { Seed = 7 })));
    }

    // Whatever day a reviewer sets it up, there is a current semester with history before today.
    [Theory]
    [InlineData("2026-12-01", "Fall 2026")]
    [InlineData("2026-12-20", "Fall 2026")]
    [InlineData("2027-01-05", "Fall 2026")]
    [InlineData("2027-03-15", "Spring 2027")]
    [InlineData("2027-06-30", "Spring 2027")]
    [InlineData("2027-08-30", "Spring 2027")]
    public void Any_day_gives_a_current_semester_with_history(string day, string name)
    {
        var today = DateTime.Parse(day, System.Globalization.CultureInfo.InvariantCulture);
        var options = DemoSiteOptions.ForToday(2026, today);
        var demo = DemoSite.Create(options);

        Assert.Equal(name, options.Current.Name);
        Assert.InRange(today, options.Current.Start.AddDays(42), options.Current.End);
        Assert.True(options.Previous.End < options.Current.Start);
        Assert.True(demo.Observations.Count(o => o.Semester == options.Current && o.Status == ObservationStatus.Completed) > 60);
        Assert.Contains(demo.Observations, o => o.Session is not null && o.StartsAt.Date > today);
    }

    [Fact]
    public void Observations_follow_the_apps_rules()
    {
        var observations = site.Observations;

        foreach (var group in observations.Where(o => o.Status == ObservationStatus.Completed).GroupBy(o => (o.Tutor, o.Semester)))
        {
            var done = group.OrderBy(o => o.StartsAt).ToList();
            Assert.True(done.Count <= 2, $"{group.Key.Tutor.Name} has {done.Count} in {group.Key.Semester.Name}");
            Assert.Equal(Enumerable.Range(1, done.Count).Cast<int?>(), done.Select(o => o.Number));
            if (done.Count == 2)
            {
                Assert.True((done[1].StartsAt.Date - done[0].StartsAt.Date).TotalDays >= ObservationRules.DaysBetweenObservations);
            }
        }

        Assert.All(observations, o =>
        {
            Assert.False(o.Tutor.IsProgramAssistant);
            Assert.False(o.StartsAt.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);
            Assert.Equal(o.Status == ObservationStatus.Completed, o.Form is { Submitted: true });
            if (o.Form is { Submitted: false }) Assert.Equal(ObservationStatus.Scheduled, o.Status);
            if (o.Semester == site.Previous) Assert.NotEqual(ObservationStatus.Scheduled, o.Status);
            // Only something claimed ahead (or released, or cancelled in Navigate) is after today.
            if (o.StartsAt.Date >= Today) Assert.NotNull(o.Session);
        });

        Assert.All(observations.Where(o => o.Form is { Submitted: true }).Select(o => o.Form!), form =>
        {
            Assert.All(form.Ratings, r => Assert.InRange(r!.Value, 1, 4));
            Assert.All(form.Tasks, a => Assert.Contains(a, new[] { "Yes", "No", "N/A" }));
            Assert.NotEmpty(form.DidWell);
            Assert.NotEmpty(form.Goal);
            Assert.NotNull(form.PostMeetingDate);
        });

        // One live claim per tutor and per appointment, as the unique indexes require.
        var live = observations.Where(o => o.Status == ObservationStatus.Scheduled && o.Session is not null).ToList();
        Assert.Equal(live.Count, live.Select(o => o.Tutor).Distinct().Count());
        Assert.Equal(live.Count, live.Select(o => o.Session).Distinct().Count());

        Assert.Equal(8, observations.Sum(o => o.Form?.Corrections.Count ?? 0));
        Assert.InRange(observations.Count(o => o.Form is { Submitted: false }), 1, 4);
    }

    [Fact]
    public async Task Writes_the_site_and_the_app_reads_it()
    {
        var result = await WriteAsync();
        output.WriteLine(result.ToString());

        await using var db = factory.CreateDbContext();
        Assert.Equal(["Fall 2026", "Spring 2026"], await db.Semesters.OrderBy(s => s.Name).Select(s => s.Name).ToListAsync());
        Assert.Equal(site.Tutors.Count, await db.Tutors.CountAsync());
        Assert.Equal(site.Tutors.Count(t => t.OnPrevious) + site.Tutors.Count(t => t.OnCurrent), await db.SemesterTutors.CountAsync());
        Assert.Equal(result.Forms + result.Drafts, await db.ObservationForms.CountAsync());
        Assert.Equal((result.Forms + result.Drafts) * RubricData.Rows.Length, await db.EvalScores.CountAsync());

        // Each kept version differs from the form as it is now.
        var revisions = await db.ObservationFormRevisions.Include(r => r.ObservationForm).ThenInclude(f => f.Scores)
            .Include(r => r.ObservationForm).ThenInclude(f => f.Tasks).Include(r => r.ObservationForm).ThenInclude(f => f.Observation)
            .ToListAsync();
        Assert.Equal(result.Corrections, revisions.Count);
        Assert.All(revisions, r => Assert.NotEmpty(FormSnapshot.FromJson(r.Snapshot)
            .ChangedFields(FormSnapshot.Of(r.ObservationForm, r.ObservationForm.Observation.MeetingType))));

        // PA accounts: can sign in, have the PA role and are linked to their observer row.
        await using (var scope = services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var pas = await users.GetUsersInRoleAsync(Roles.ProgramAssistant);
            Assert.Equal(result.Accounts, pas.Count);
            Assert.All(pas, u => Assert.EndsWith("@" + DemoSite.EmailDomain, u.Email));
            Assert.True(await users.CheckPasswordAsync(pas[0], Password));
            Assert.Equal(result.Accounts, await db.ProgramAssistants.CountAsync(p => p.ApplicationUserId != null));
        }

        // The Activity entries never hold the written feedback.
        var activity = await db.AuditEntries.Where(e => e.Details!.Contains("\"Demo\":true")).ToListAsync();
        Assert.Equal(result.ActivityEntries, activity.Count);
        var feedback = await db.ObservationForms.Select(f => f.DidWell).Where(d => d != "").Take(20).ToListAsync();
        Assert.DoesNotContain(activity, e => feedback.Any(text => e.Summary.Contains(text) || e.Details!.Contains(text)));
        Assert.Contains(activity, e => e.Summary.StartsWith("Changed the submitted form", StringComparison.Ordinal));

        // The app's services read it.
        var clock = new FakeTimeProvider(new DateTimeOffset(Today.AddHours(8), TimeSpan.Zero));
        var audit = TestAudit.Log(factory, clock, TestAudit.Ga);
        var semesters = new SemesterService(factory, clock, audit);
        var tracking = new TrackingService(factory, clock, semesters, audit, new FixedCurrentUser(TestAudit.Ga));

        Assert.Equal(site.Tutors.Count(t => t.OnCurrent), (await tracking.GetRowsAsync()).Count);
        Assert.Equal(site.Tutors.Count(t => !t.OnCurrent), (await tracking.ListOffRosterAsync()).Count);

        var stats = await new StatisticsService(factory, tracking, semesters, clock).GetAsync(includeObservers: true);
        Assert.Equal("Fall 2026", stats!.SemesterName);

        var observerId = await db.ProgramAssistants.Where(p => p.ApplicationUserId != null).Select(p => p.ProgramAssistantId).FirstAsync();
        var board = await new SchedulingService(factory, semesters, audit).ListBoardAsync(observerId, Today, Today.AddDays(22), Today.AddHours(8));
        output.WriteLine($"Board: {board.Count} rows, {board.Count(r => r.Claimable)} claimable, {board.Count(r => r.UpForGrabs)} up for grabs");
        Assert.Contains(board, r => r.Claimable && !r.UpForGrabs);
        Assert.Contains(board, r => r.UpForGrabs);
        Assert.Contains(board, r => !r.Claimable && r.Reason is not null);
    }

    [Fact]
    public async Task The_appointments_csv_imports_cleanly()
    {
        await WriteAsync();
        var csv = DemoSiteWriter.AppointmentsCsv(site);

        var preview = await new AppointmentImporter(factory, TestAudit.Log(factory, TimeProvider.System, TestAudit.Ga)).AnalyzeAsync(new StringReader(csv));

        Assert.Empty(preview.Problems);
        Assert.Empty(preview.UnmatchedTutors);
        Assert.Empty(preview.OffRoster);
        Assert.Equal(site.Sessions.Count(s => !s.InDatabase && !s.Canceled && s.StartsAt.Date >= Today), preview.ToAdd);
        Assert.Equal(0, preview.ToUpdate);
        Assert.True(preview.ToAdd > 0 && preview.Unchanged > 0, $"add {preview.ToAdd}, unchanged {preview.Unchanged}");
    }

    [Fact]
    public async Task Replace_swaps_the_demo_and_keeps_other_accounts_and_activity()
    {
        await WriteAsync();
        await using (var db = factory.CreateDbContext())
        {
            db.AuditEntries.Add(new AuditEntry { OccurredAt = DateTime.UtcNow, UserName = "ga@example.com", Action = "account.sign-in", Summary = "Signed in" });
            await db.SaveChangesAsync();
        }

        var other = DemoSite.Create(Options with { Seed = 7 });
        var result = await WriteAsync(other, replace: true);

        await using var check = factory.CreateDbContext();
        Assert.Equal(other.Tutors.Count, await check.Tutors.CountAsync());
        Assert.Equal(other.Observations.Count, await check.Observations.CountAsync());
        Assert.Equal(result.Accounts + 1, await check.Users.CountAsync());   // the demo PAs and the GA
        Assert.Equal(result.ActivityEntries + 1, await check.AuditEntries.CountAsync());
        Assert.True(await check.Users.AnyAsync(u => u.Email == "ga@example.com"));
    }

    [Fact]
    public async Task Refuses_a_database_with_data_unless_replace()
    {
        await WriteAsync();
        await Assert.ThrowsAsync<DemoSiteBlockedException>(() => WriteAsync());
    }

    [Fact]
    public async Task Dry_run_saves_nothing()
    {
        var result = await WriteAsync(dryRun: true);

        Assert.True(result.Forms > 0);
        await using var db = factory.CreateDbContext();
        Assert.Equal(0, await db.Tutors.CountAsync());
        Assert.Equal(0, await db.AuditEntries.CountAsync());
        Assert.Equal(1, await db.Users.CountAsync());
    }

    [Fact]
    public async Task A_password_the_app_would_refuse_is_refused_first()
    {
        await Assert.ThrowsAsync<DemoSiteBlockedException>(() => WriteAsync(password: "short"));

        await using var db = factory.CreateDbContext();
        Assert.Equal(0, await db.Tutors.CountAsync());
    }
}
