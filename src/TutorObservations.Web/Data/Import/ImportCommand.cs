using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace TutorObservations.Web.Data.Import;

// Command-line entry point:
//   dotnet run --project src/TutorObservations.Web -- import <workbook.xlsx>
//       --semester "Fall 2026" --start 2026-08-24 --end 2026-12-12 [--dry-run] [--replace] [--verbose]
public static class ImportCommand
{
    public const string Name = "import";

    private const string Usage = """
        Usage:
          dotnet run --project src/TutorObservations.Web -- import <workbook.xlsx> --semester "Fall 2026" --start 2026-08-24 --end 2026-12-12 [options]

        Options:
          --dry-run   Check everything (including database rules) and roll back. Nothing is saved.
          --replace   Delete ALL existing tutors, PAs, observations, forms, locations and semesters first.
          --verbose   Also list informational notes, not just warnings and errors.
        """;

    public static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        if (!TryParseArgs(args, out var file, out var options, out var dryRun, out var replace, out var verbose, out var error))
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine(Usage);
            return 2;
        }

        if (!File.Exists(file))
        {
            Console.Error.WriteLine($"File not found: {file}");
            return 2;
        }

        var factory = services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
            if (pending.Count > 0)
            {
                Console.Error.WriteLine($"The database is missing {pending.Count} migration(s) ({string.Join(", ", pending)}). " +
                    "Run the app once (it applies migrations at startup in Development) and try again.");
                return 1;
            }
        }

        Console.WriteLine($"Reading {Path.GetFileName(file)} ...");
        var parsed = ObservationWorkbookParser.Parse(file!);
        Console.WriteLine($"  Tracking tab:     {parsed.Tutors.Count} tutors");
        Console.WriteLine($"  PA lists:         {parsed.ProgramAssistants.Select(p => p.Initials).Distinct().Count()} PAs");
        Console.WriteLine($"  Scheduling tabs:  {string.Join(", ", parsed.ScheduleSheets)} ({parsed.Attempts.Count} rows)");

        ImportResult result;
        try
        {
            // Recorded in the audit log as "command line": there is no signed-in user here.
            var audit = new Audit.AuditLog(factory, services.GetRequiredService<TimeProvider>(), new Audit.CommandLineUser());
            result = await new ObservationWorkbookImporter(factory, audit).ImportAsync(parsed, options!, replace, dryRun);
        }
        catch (ImportBlockedException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }

        PrintSummary(result.Plan);
        PrintIssues(result.Plan.Report, verbose);

        if (result.Plan.Report.HasErrors)
        {
            Console.Error.WriteLine("Nothing was saved. Fix the errors above in the workbook and run the import again.");
            return 1;
        }

        Console.WriteLine(result.Saved
            ? "Saved to the database."
            : "Dry run: everything checked out, nothing was saved. Run again without --dry-run to save.");
        return 0;
    }

    private static void PrintSummary(ImportPlan plan)
    {
        var observations = plan.Observations.ToList();
        Console.WriteLine();
        Console.WriteLine($"Semester:           {plan.Semester.Name} ({plan.Semester.StartDate:M/d/yyyy} to {plan.Semester.EndDate:M/d/yyyy})");
        Console.WriteLine($"Tutors:             {plan.Tutors.Count} ({plan.Tutors.Count(t => t.Status == "New")} new, {plan.Tutors.Count(t => t.Status == "PA")} PAs)");
        Console.WriteLine($"Program Assistants: {plan.ProgramAssistants.Count}");
        Console.WriteLine($"Locations:          {plan.Locations.Count}");
        Console.WriteLine($"Observations:       {observations.Count}");
        foreach (var group in observations.GroupBy(o => o.Status).OrderBy(g => g.Key))
        {
            Console.WriteLine($"  {group.Key,-17} {group.Count()}");
        }
        var counts = plan.Tutors.Where(t => t.Status != "PA")
            .GroupBy(t => t.Observations.Count(o => o.ObservationNumber is not null))
            .OrderBy(g => g.Key)
            .Select(g => $"{g.Key} obs: {g.Count()}");
        Console.WriteLine($"Tutors (not PAs) by completed observations: {string.Join(" · ", counts)}");
    }

    private static void PrintIssues(ImportReport report, bool verbose)
    {
        var shown = report.Issues.Where(i => verbose || i.Severity != IssueSeverity.Info).ToList();
        Console.WriteLine();
        Console.WriteLine($"Errors: {report.Count(IssueSeverity.Error)}  Warnings: {report.Count(IssueSeverity.Warning)}  Notes: {report.Count(IssueSeverity.Info)}" +
            (verbose ? "" : " (use --verbose to list notes)"));
        foreach (var issue in shown.OrderByDescending(i => i.Severity))
        {
            Console.WriteLine($"  {issue}");
        }
        Console.WriteLine();
    }

    private static bool TryParseArgs(string[] args, out string? file, out ImportOptions? options,
        out bool dryRun, out bool replace, out bool verbose, out string error)
    {
        file = null; options = null; dryRun = replace = verbose = false; error = "";
        string? semester = null, start = null, end = null;

        for (var i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (args[i])
            {
                case "--semester": semester = Next(); break;
                case "--start": start = Next(); break;
                case "--end": end = Next(); break;
                case "--dry-run": dryRun = true; break;
                case "--replace": replace = true; break;
                case "--verbose": verbose = true; break;
                case var a when a.StartsWith("--"): error = $"Unknown option {a}."; return false;
                default: file ??= args[i]; break;
            }
        }

        if (file is null) { error = "Missing the workbook path."; return false; }
        if (string.IsNullOrWhiteSpace(semester)) { error = "Missing --semester (for example \"Fall 2026\")."; return false; }
        if (!DateTime.TryParseExact(start, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var startDate)
            || !DateTime.TryParseExact(end, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var endDate))
        {
            error = "--start and --end are required, as yyyy-MM-dd.";
            return false;
        }
        if (endDate < startDate) { error = "--end is before --start."; return false; }

        options = new ImportOptions(semester, startDate, endDate);
        return true;
    }
}
