using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using TutorObservations.DemoData;
using TutorObservations.Tests.Audit;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Import;
using TutorObservations.Web.Data.Scheduling;
using TutorObservations.Web.Data.Tracking;
using Xunit.Abstractions;

namespace TutorObservations.Tests.Import;

// The fake Navigate export must load on top of the fake workbook with nothing unmatched, and give
// Find a Session a mix of claimable and refused appointments, so the demo shows the rules working.
public sealed class DemoAppointmentsTests : IDisposable
{
    private static readonly DateTime Today = new(2026, 11, 10);
    private static readonly DemoOptions Options = new(2026, Today, DemoOptions.DefaultStart, DemoOptions.DefaultEnd);
    private static readonly ImportOptions Fall2026 = new("Fall 2026", DemoOptions.DefaultStart, DemoOptions.DefaultEnd);

    private readonly ITestOutputHelper output;
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestDbFactory factory;
    private readonly DemoRoster roster = DemoRoster.Create(Options);
    private readonly string csv;

    public DemoAppointmentsTests(ITestOutputHelper output)
    {
        this.output = output;
        csv = DemoAppointmentsGenerator.ToCsv(DemoAppointmentsGenerator.Create(roster));

        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();
    }

    public void Dispose() => connection.Dispose();

    private int DataRows => csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length - 1;

    private async Task ImportWorkbookAsync()
    {
        using var xlsx = DemoWorkbookGenerator.Write(roster);
        await new ObservationWorkbookImporter(factory, TestAudit.Log(factory, TimeProvider.System)).ImportAsync(ObservationWorkbookParser.Parse(xlsx), Fall2026, replace: false, dryRun: false);
    }

    private Task<ImportPreview> PreviewAsync() => new AppointmentImporter(factory, TestAudit.Log(factory, TimeProvider.System)).AnalyzeAsync(new StringReader(csv));

    [Fact]
    public async Task Every_appointment_matches_a_tutor_on_the_workbook()
    {
        await ImportWorkbookAsync();
        var preview = await PreviewAsync();

        Assert.Empty(preview.Problems);
        Assert.Empty(preview.UnmatchedTutors);
        Assert.Equal(DataRows, preview.ToAdd);
        output.WriteLine($"{DataRows} appointments for {preview.Rows.Select(r => r.TutorId).Distinct().Count()} tutors");
    }

    [Fact]
    public async Task Importing_the_file_twice_adds_nothing_the_second_time()
    {
        await ImportWorkbookAsync();
        var importer = new AppointmentImporter(factory, TestAudit.Log(factory, TimeProvider.System));
        await importer.ApplyAsync(await PreviewAsync());

        var again = await PreviewAsync();

        Assert.Equal(0, again.ToAdd);
        Assert.Equal(0, again.ToUpdate);
        Assert.Equal(DataRows, again.Unchanged);
    }

    [Fact]
    public async Task Find_a_session_has_claimable_and_refused_appointments()
    {
        await ImportWorkbookAsync();
        await new AppointmentImporter(factory, TestAudit.Log(factory, TimeProvider.System)).ApplyAsync(await PreviewAsync());

        var now = Today.AddHours(8); // before the first appointment of the day
        var clock = new FakeTimeProvider(new DateTimeOffset(now, TimeSpan.Zero));
        var tutors = (await new TrackingService(factory, clock, new SemesterService(factory, clock, TestAudit.Log(factory, clock)), TestAudit.Log(factory, clock), new FixedCurrentUser(TestAudit.Ga)).GetRowsAsync())
            .ToDictionary(t => t.Id);
        await using var db = factory.CreateDbContext();
        var sessions = await db.TutoringSessions.AsNoTracking().ToListAsync();
        var nobodyBooked = new ObserverFacts(0, []);

        var decisions = sessions
            .Select(s => SchedulingRules.CanClaim(
                new SessionFacts(s.Id, s.StartsAt, s.EndsAt, s.Status),
                tutors[s.TutorId],
                nobodyBooked,
                tutorHasLiveObservation: false,
                sessionHasLiveObservation: false,
                now))
            .ToList();

        var refused = decisions.Where(d => !d.Allowed).GroupBy(d => d.Reason).ToDictionary(g => g.Key!, g => g.Count());
        output.WriteLine($"Claimable: {decisions.Count(d => d.Allowed)}");
        foreach (var (reason, count) in refused)
        {
            output.WriteLine($"Refused ({count}): {reason}");
        }

        Assert.True(decisions.Count(d => d.Allowed) >= 60, "Too few claimable appointments for a demo.");
        Assert.InRange(refused.GetValueOrDefault("This tutor already has both observations."), 3, 15);
        Assert.InRange(refused.GetValueOrDefault("A tutor's observations must be at least 14 days apart."), 3, 15);
        Assert.Equal(2, refused.Count); // nothing refused for any other reason
        Assert.DoesNotContain(sessions, s => tutors[s.TutorId].Status == "PA");
    }

    [Fact]
    public void Looks_like_the_real_export()
    {
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(DemoAppointmentsGenerator.Header, lines[0]);
        Assert.DoesNotContain('\r', csv);
        Assert.All(lines.Skip(1), line =>
        {
            var f = line.Split(',');
            Assert.Equal(8, f.Length);
            Assert.Matches(new Regex(@"^Student \d{4}$"), f[1]);          // obviously fake students
            Assert.Matches(new Regex(@"^student\d{4}@example\.edu$"), f[2]);
            Assert.Matches(new Regex(@"^\d{1,2}/\d{1,2}/2026 \d{1,2}:\d{2} (AM|PM)$"), f[4]);
            Assert.Contains(f[7], DemoRoster.Locations);
        });

        // Weekdays, today to today + 21, 9 AM to 6 PM, 30 or 60 minutes.
        Assert.All(DemoAppointmentsGenerator.Create(roster), a =>
        {
            Assert.InRange(a.StartsAt.Date, Today, Today.AddDays(DemoAppointmentsGenerator.DaysAhead));
            Assert.False(a.StartsAt.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);
            Assert.True(a.StartsAt.Hour >= 9 && a.EndsAt <= a.StartsAt.Date.AddHours(18), $"{a.StartsAt} to {a.EndsAt}");
            Assert.Contains((a.EndsAt - a.StartsAt).TotalMinutes, new[] { 30.0, 60.0 });
        });
    }

    [Fact]
    public void Same_seed_gives_the_same_file_and_ids()
    {
        var again = DemoAppointmentsGenerator.ToCsv(DemoAppointmentsGenerator.Create(DemoRoster.Create(Options)));
        Assert.Equal(csv, again);

        var other = DemoAppointmentsGenerator.ToCsv(DemoAppointmentsGenerator.Create(DemoRoster.Create(Options with { Seed = 7 })));
        Assert.NotEqual(csv, other);
    }
}
