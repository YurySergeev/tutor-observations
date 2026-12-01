using ClosedXML.Excel;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using TutorObservations.DemoData;
using TutorObservations.Tests.Audit;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Import;
using TutorObservations.Web.Data.Tracking;
using Xunit.Abstractions;

namespace TutorObservations.Tests.Import;

// The generated demo workbook must load through the real importer cleanly and give every
// screen something to show. Fixed seed and "today", so these numbers never drift.
public sealed class DemoWorkbookTests : IDisposable
{
    private static readonly DateTime Today = new(2026, 11, 10);
    private static readonly DemoOptions Options = new(2026, Today, DemoOptions.DefaultStart, DemoOptions.DefaultEnd);
    private static readonly ImportOptions Fall2026 = new("Fall 2026", DemoOptions.DefaultStart, DemoOptions.DefaultEnd);

    private readonly ITestOutputHelper output;
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestDbFactory factory;

    public DemoWorkbookTests(ITestOutputHelper output)
    {
        this.output = output;
        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();
    }

    public void Dispose() => connection.Dispose();

    private static ParsedWorkbook Parse(DemoOptions options)
    {
        using var stream = DemoWorkbookGenerator.Create(options);
        return ObservationWorkbookParser.Parse(stream);
    }

    private static ImportPlan Plan() => ImportPlanBuilder.Build(Parse(Options), Fall2026);

    [Fact]
    public void Imports_with_no_errors_or_warnings()
    {
        var plan = Plan();
        foreach (var issue in plan.Report.Issues)
        {
            output.WriteLine(issue.ToString());
        }

        Assert.False(plan.Report.HasErrors);
        Assert.DoesNotContain(plan.Report.Issues, i => i.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void Has_the_expected_people_and_places()
    {
        var parsed = Parse(Options);
        var plan = ImportPlanBuilder.Build(parsed, Fall2026);

        var tutorCount = DemoRoster.NewTutorCount + DemoRoster.ReturningTutorCount;
        Assert.Equal(tutorCount + DemoRoster.ProgramAssistantCount, plan.Tutors.Count); // PAs are on Tracking too
        Assert.Equal(DemoRoster.NewTutorCount, plan.Tutors.Count(t => t.Status == "New"));
        Assert.Equal(DemoRoster.ReturningTutorCount, plan.Tutors.Count(t => t.Status is null));
        Assert.Equal(DemoRoster.ProgramAssistantCount, plan.Tutors.Count(t => t.Status == "PA"));

        Assert.Equal(DemoRoster.ProgramAssistantCount, plan.ProgramAssistants.Count);
        Assert.All(plan.ProgramAssistants, p =>
        {
            Assert.InRange(p.Initials.Length, 2, 3);
            Assert.NotEqual("", p.FirstName); // every observing PA is in a PA list
        });

        Assert.Equal(DemoRoster.Locations.Order(), plan.Locations.Select(l => l.Name).Order());
        Assert.Equal(["Aug 24 to Sept 30", "Oct 1 to Oct 31", "Nov 1 to Nov 30"], parsed.ScheduleSheets);
    }

    [Fact]
    public void Completed_observations_follow_the_rules()
    {
        var plan = Plan();

        foreach (var tutor in plan.Tutors.Where(t => t.Status != "PA"))
        {
            var completed = tutor.Observations
                .Where(o => o.Status == ObservationStatus.Completed)
                .OrderBy(o => o.CompletedDate)
                .ToList();

            Assert.True(completed.Count <= 2, $"{tutor.User} has {completed.Count} completed observations.");
            Assert.All(completed, o => Assert.True(o.CompletedDate < Today));
            if (completed.Count == 2)
            {
                var gap = (completed[1].CompletedDate!.Value - completed[0].CompletedDate!.Value).Days;
                Assert.True(gap >= 14, $"{tutor.User}: observations {gap} days apart.");
            }
        }

        Assert.All(plan.Tutors.Where(t => t.Status == "PA"), pa => Assert.Empty(pa.Observations));
    }

    [Fact]
    public void Rows_are_weekday_working_hours_inside_the_semester()
    {
        var parsed = Parse(Options);

        Assert.All(parsed.Attempts, a =>
        {
            var date = a.Date!.Value;
            Assert.InRange(date, DemoOptions.DefaultStart, DemoOptions.DefaultEnd);
            Assert.False(date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday, $"{a.Sheet}!{a.Row} is on a weekend.");
            Assert.InRange(a.Time!.Value, new TimeSpan(9, 0, 0), new TimeSpan(17, 30, 0));
            Assert.NotNull(a.ObserverInitials);
            Assert.NotNull(a.Location);
            Assert.Equal(a.Location == DemoRoster.OnlineLocation ? MeetingType.Virtual : MeetingType.InPerson, a.MeetingType);
        });

        // Upcoming rows have no outcome, so they import as Scheduled.
        var upcoming = parsed.Attempts.Where(a => a.Date >= Today).ToList();
        Assert.NotEmpty(upcoming);
        Assert.All(upcoming, a => Assert.Null(a.Happened));
        Assert.All(upcoming, a => Assert.True(a.Date <= Today.AddDays(14)));
    }

    [Fact]
    public void Outcomes_are_roughly_the_planned_mix()
    {
        var past = Parse(Options).Attempts.Where(a => a.Date < Today).ToList();
        double Share(bool? happened) => past.Count(a => a.Happened == happened) / (double)past.Count;

        output.WriteLine($"{past.Count} past rows: Yes {Share(true):P0}, No {Share(false):P0}, blank {Share(null):P0}");
        Assert.InRange(Share(true), 0.45, 0.65);   // about 55%
        Assert.InRange(Share(false), 0.20, 0.40);  // about 30%
        Assert.InRange(Share(null), 0.07, 0.25);   // about 15%
    }

    [Fact]
    public async Task Every_tracking_grid_view_has_someone_in_it()
    {
        await new ObservationWorkbookImporter(factory, TestAudit.Log(factory, TimeProvider.System)).ImportAsync(Parse(Options), Fall2026, replace: false, dryRun: false);
        var clock = new FakeTimeProvider(new DateTimeOffset(Today.AddHours(12), TimeSpan.Zero));
        var rows = await new TrackingService(factory, clock, new SemesterService(factory, clock, TestAudit.Log(factory, clock)), TestAudit.Log(factory, clock), new FixedCurrentUser(TestAudit.Ga)).GetRowsAsync();

        foreach (var filter in ObservationRules.Filters)
        {
            var count = ObservationRules.Apply(filter, rows, Today).Count();
            output.WriteLine($"{filter}: {count}");
            Assert.True(count > 0, $"The '{filter}' view is empty.");
        }
    }

    [Fact]
    public void Same_seed_gives_the_same_workbook()
    {
        Assert.Equal(Cells(Options), Cells(Options));
        Assert.NotEqual(Cells(Options), Cells(Options with { Seed = 7 }));
    }

    // Every non-empty cell as "Sheet!A1=value", so two workbooks can be compared by content.
    private static List<string> Cells(DemoOptions options)
    {
        using var stream = DemoWorkbookGenerator.Create(options);
        using var wb = new XLWorkbook(stream);
        return wb.Worksheets
            .SelectMany(s => s.CellsUsed().Select(c => $"{s.Name}!{c.Address}={c.Value}"))
            .ToList();
    }
}
