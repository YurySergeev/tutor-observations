using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TutorObservations.Tests;
using TutorObservations.Tests.Audit;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Audit;
using TutorObservations.Web.Data.Import;

namespace TutorObservations.Tests.Import;

public class WorkbookParserTests
{
    private static ParsedWorkbook Parse(Action<ClosedXML.Excel.XLWorkbook>? customize = null)
    {
        using var stream = TestWorkbook.Create(customize);
        return ObservationWorkbookParser.Parse(stream);
    }

    [Fact]
    public void Reads_tracking_rows_and_skips_the_example_row()
    {
        var parsed = Parse();

        Assert.Equal(["Tester, Ann", "Sample, Ben", "Demo, Cal", "Extra, Dee"], parsed.Tutors.Select(t => t.Name));
        var ben = parsed.Tutors.Single(t => t.Name == "Sample, Ben");
        Assert.Equal("bsample2", ben.Username); // usernames are stored lower case
        Assert.Equal(new DateTime(2026, 9, 1), ben.Observation1);
        Assert.Equal("Session was short", ben.Notes);
    }

    [Fact]
    public void Reads_only_visible_scheduling_tabs()
    {
        var parsed = Parse();

        Assert.Equal(["Aug 30 to Sept 30"], parsed.ScheduleSheets);
        Assert.Equal(5, parsed.Attempts.Count);
        Assert.DoesNotContain(parsed.Attempts, a => a.TutorName == "Nobody, Here");
    }

    [Fact]
    public void Cleans_up_cell_values()
    {
        var parsed = Parse();
        var row = parsed.Attempts.Single(a => a.Row == 4);

        Assert.Equal("BB", row.ObserverInitials);            // "BB " trimmed
        Assert.Equal("Sample, Ben", row.TutorName);          // double space collapsed
        Assert.Equal(new TimeSpan(12, 30, 0), row.Time);
        Assert.Equal(MeetingType.InPerson, row.MeetingType); // "In-Person"
        Assert.Equal(AppointmentType.DropIn, row.AppointmentType); // "Drop-in"
        Assert.False(row.Happened);
        Assert.Null(parsed.Attempts.Single(a => a.Row == 5).Happened);
    }

    [Fact]
    public void Finds_columns_by_header_even_if_they_move()
    {
        var parsed = Parse(wb => wb.Worksheet("Tracking").Column(4).InsertColumnsBefore(1));

        Assert.Equal("New", parsed.Tutors.Single(t => t.Name == "Tester, Ann").Status);
        Assert.Equal(new DateTime(2026, 8, 31), parsed.Tutors.Single(t => t.Name == "Tester, Ann").Observation1);
    }

    [Fact]
    public void Collects_pa_lists_from_every_tab()
    {
        var parsed = Parse();

        Assert.Equal(["AA", "BB", "CC"], parsed.ProgramAssistants.Select(p => p.Initials).Distinct().Order());
    }
}

public class ImportPlanBuilderTests
{
    private static readonly ImportOptions Fall2026 = new("Fall 2026", new DateTime(2026, 8, 24), new DateTime(2026, 12, 12));

    private static ImportPlan Plan()
    {
        using var stream = TestWorkbook.Create();
        return ImportPlanBuilder.Build(ObservationWorkbookParser.Parse(stream), Fall2026);
    }

    [Fact]
    public void Maps_did_observ_happen_to_a_status()
    {
        var plan = Plan();
        var ben = plan.Tutors.Single(t => t.User == "bsample2");

        // 9/1 "No" on the scheduling tab, but Tracking lists 9/1 as Observ 1: Tracking wins.
        var sept1 = ben.Observations.Single(o => o.ScheduledDate!.Value.Date == new DateTime(2026, 9, 1));
        Assert.Equal(ObservationStatus.Completed, sept1.Status);
        Assert.Contains(plan.Report.Issues, i => i.Severity == IssueSeverity.Warning && i.Where == "Tracking!4");

        // 9/8 has no outcome yet.
        var sept8 = ben.Observations.Single(o => o.ScheduledDate!.Value.Date == new DateTime(2026, 9, 8));
        Assert.Equal(ObservationStatus.Scheduled, sept8.Status);
        Assert.Equal(new DateTime(2026, 9, 8, 9, 0, 0), sept8.ScheduledDate);
        Assert.Null(sept8.ObservationNumber);

        var cal = plan.Tutors.Single(t => t.User == "cdemo");
        Assert.Equal(ObservationStatus.Canceled, cal.Observations.Single().Status);
    }

    [Fact]
    public void Numbers_completed_observations_in_date_order()
    {
        var ann = Plan().Tutors.Single(t => t.User == "atester");

        var completed = ann.Observations.Where(o => o.Status == ObservationStatus.Completed).OrderBy(o => o.CompletedDate).ToList();
        Assert.Equal([1, 2], completed.Select(o => o.ObservationNumber!.Value));
    }

    [Fact]
    public void Adds_tracking_only_observations()
    {
        var dee = Plan().Tutors.Single(t => t.User == "dextra");

        var only = Assert.Single(dee.Observations);
        Assert.Equal(ObservationStatus.Completed, only.Status);
        Assert.Equal(1, only.ObservationNumber);
        Assert.Null(only.ProgramAssistant);
    }

    [Fact]
    public void Flags_completed_rows_missing_from_tracking()
    {
        var plan = Plan();

        // Ann's 9/15 observation is "Yes" on the scheduling tab but not in Observ 2 on Tracking.
        Assert.Contains(plan.Report.Issues, i => i.Where == "Tracking!3" && i.Message.Contains("9/15/2026"));
    }

    [Fact]
    public void Pairs_a_mistyped_tracking_date_with_the_completed_row()
    {
        // Tracking says Ann was observed 9/1; the scheduling tab has her completed observations on 8/31 and 9/15.
        using var stream = TestWorkbook.Create(wb => wb.Worksheet("Tracking").Cell("E3").Value = new DateTime(2026, 9, 1));
        var plan = ImportPlanBuilder.Build(ObservationWorkbookParser.Parse(stream), Fall2026);
        var ann = plan.Tutors.Single(t => t.User == "atester");

        Assert.Equal(2, ann.Observations.Count); // no extra Tracking-only observation
        var paired = ann.Observations.Single(o => o.ScheduledDate!.Value.Date == new DateTime(2026, 8, 31));
        Assert.Equal(new DateTime(2026, 9, 1), paired.CompletedDate);
        Assert.Equal(1, paired.ObservationNumber);
        Assert.Contains(plan.Report.Issues, i => i.Where == "Tracking!3" && i.Message.Contains("8/31/2026") && i.Message.Contains("9/1/2026"));
    }

    [Fact]
    public void Links_people_and_places()
    {
        var plan = Plan();

        Assert.Equal(["CUE 112", "Library 2nd Floor"], plan.Locations.Select(l => l.Name).Order());
        Assert.Contains(plan.ProgramAssistants, p => p is { Initials: "BB", FirstName: "Bo", LastName: "Baker" });
        // "ZZ" is not in any PA list: added without a name and reported.
        Assert.Contains(plan.ProgramAssistants, p => p is { Initials: "ZZ", FirstName: "" });
        Assert.Contains(plan.Report.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("'ZZ'"));
        Assert.All(plan.Observations, o => Assert.Same(plan.Semester, o.Semester));
    }

    [Fact]
    public void Numbers_every_completed_observation_not_just_two()
    {
        // Ann already has "Yes" rows on 8/31 and 9/15; add a third on 9/29.
        using var stream = TestWorkbook.Create(wb =>
        {
            var s = wb.Worksheet("Aug 30 to Sept 30");
            s.Cell(8, 1).Value = "AA";
            s.Cell(8, 2).Value = "Tester, Ann";
            s.Cell(8, 3).Value = new DateTime(2026, 9, 29);
            s.Cell(8, 4).Value = new TimeSpan(10, 0, 0);
            s.Cell(8, 5).Value = "In-Person";
            s.Cell(8, 6).Value = "Scheduled";
            s.Cell(8, 7).Value = "CUE 112";
            s.Cell(8, 8).Value = "Yes";
        });
        var plan = ImportPlanBuilder.Build(ObservationWorkbookParser.Parse(stream), Fall2026);

        var ann = plan.Tutors.Single(t => t.User == "atester");
        var numbers = ann.Observations
            .Where(o => o.Status == ObservationStatus.Completed)
            .OrderBy(o => o.CompletedDate)
            .Select(o => o.ObservationNumber!.Value);
        Assert.Equal([1, 2, 3], numbers);
        Assert.DoesNotContain(plan.Report.Issues, i => i.Message.Contains("only the first two are numbered"));
    }

    [Fact]
    public void Unknown_tutor_is_an_error()
    {
        using var stream = TestWorkbook.Create(wb => wb.Worksheet("Aug 30 to Sept 30").Cell("B7").Value = "Ghost, Gus");
        var plan = ImportPlanBuilder.Build(ObservationWorkbookParser.Parse(stream), Fall2026);

        Assert.True(plan.Report.HasErrors);
        Assert.Contains(plan.Report.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("Ghost, Gus"));
    }
}

public sealed class ObservationWorkbookImporterTests : IDisposable
{
    private static readonly ImportOptions Fall2026 = new("Fall 2026", new DateTime(2026, 8, 24), new DateTime(2026, 12, 12));
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestDbFactory factory;

    public ObservationWorkbookImporterTests()
    {
        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();
    }

    public void Dispose() => connection.Dispose();

    private static ParsedWorkbook Parsed()
    {
        using var stream = TestWorkbook.Create();
        return ObservationWorkbookParser.Parse(stream);
    }

    [Fact]
    public async Task Saves_everything()
    {
        var result = await new ObservationWorkbookImporter(factory, TestAudit.Log(factory, TimeProvider.System)).ImportAsync(Parsed(), Fall2026, replace: false, dryRun: false);

        Assert.True(result.Saved);
        await using var db = factory.CreateDbContext();
        Assert.Equal(4, await db.Tutors.CountAsync());
        Assert.Equal(6, await db.Observations.CountAsync()); // 5 scheduling rows + 1 Tracking-only (Dee)
        Assert.Equal(1, await db.Semesters.CountAsync());
        Assert.Equal(4, await db.SemesterTutors.CountAsync()); // everyone on the tracking tab is on the semester's roster
        var ann = await db.Tutors.Include(t => t.Observations).ThenInclude(o => o.ProgramAssistant).SingleAsync(t => t.User == "atester");
        Assert.All(ann.Observations, o => Assert.Equal("AA", o.ProgramAssistant!.Initials));
    }

    [Fact]
    public async Task Dry_run_saves_nothing()
    {
        var result = await new ObservationWorkbookImporter(factory, TestAudit.Log(factory, TimeProvider.System)).ImportAsync(Parsed(), Fall2026, replace: false, dryRun: true);

        Assert.False(result.Saved);
        await using var db = factory.CreateDbContext();
        Assert.Equal(0, await db.Tutors.CountAsync());
        Assert.Equal(0, await db.Observations.CountAsync());
    }

    [Fact]
    public async Task Refuses_to_load_twice_unless_replacing()
    {
        var importer = new ObservationWorkbookImporter(factory, TestAudit.Log(factory, TimeProvider.System));
        await importer.ImportAsync(Parsed(), Fall2026, replace: false, dryRun: false);

        await Assert.ThrowsAsync<ImportBlockedException>(() => importer.ImportAsync(Parsed(), Fall2026, replace: false, dryRun: false));

        var again = await importer.ImportAsync(Parsed(), Fall2026, replace: true, dryRun: false);
        Assert.True(again.Saved);
        await using var db = factory.CreateDbContext();
        Assert.Equal(4, await db.Tutors.CountAsync());
        Assert.Equal(6, await db.Observations.CountAsync());
        Assert.Equal(4, await db.SemesterTutors.CountAsync());
    }

    [Fact]
    public async Task Each_import_is_recorded_as_the_command_line_and_a_dry_run_is_not()
    {
        var audit = new AuditLog(factory, TimeProvider.System, new CommandLineUser());
        var importer = new ObservationWorkbookImporter(factory, audit);

        await importer.ImportAsync(Parsed(), Fall2026, replace: false, dryRun: true);
        Assert.Empty(TestAudit.Entries(factory));

        await importer.ImportAsync(Parsed(), Fall2026, replace: false, dryRun: false);
        await Assert.ThrowsAsync<ImportBlockedException>(() => importer.ImportAsync(Parsed(), Fall2026, replace: false, dryRun: false));
        await importer.ImportAsync(Parsed(), Fall2026, replace: true, dryRun: false);

        var entries = TestAudit.Entries(factory);
        Assert.All(entries, e => Assert.Equal((AuditActions.WorkbookImport, "command line"), (e.Action, e.UserName)));
        Assert.Equal([AuditOutcome.Succeeded, AuditOutcome.Refused, AuditOutcome.Succeeded], entries.Select(e => e.Outcome));
        Assert.StartsWith("Imported the workbook for", entries[0].Summary);
        Assert.Contains("4 tutors", entries[0].Summary);
        Assert.Contains("6 observations", entries[0].Summary);
        Assert.EndsWith("(replaced the existing data)", entries[2].Summary);
    }

}
