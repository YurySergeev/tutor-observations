using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorObservations.Web.Data;

namespace TutorObservations.DemoData;

// "site": writes a whole fake site (DemoSite) straight into a database.
internal static class DemoSiteCommand
{
    public const string Name = "site";
    public const string ConnectionVariable = "ConnectionStrings__DefaultConnection";
    public const string PasswordVariable = "DEMO_PA_PASSWORD";

    public const string Usage = $"""
          dotnet run --project tools/TutorObservations.DemoData -- site [options]

        Writes two semesters of fake data straight into the database named by {ConnectionVariable}:
        tutors, PAs with sign-in accounts, observations with filled-in forms, appointments and Activity entries.
        The PA accounts are <username>@{DemoSite.EmailDomain}, all with the password in {PasswordVariable}.
        Start the app against the database once first, so it has the latest migrations and the roles.

        Options:
          --replace              Delete the tutors, PAs, observations, forms, appointments, locations, semesters
                                 and demo PA accounts already there first. Other accounts stay.
          --dry-run              Do everything, then roll it back. Nothing is saved.
          --appointments-out <file.csv>
                                 Also write the coming appointments as a Navigate export, to try Import Appointments.
          --seed <n>             Random seed (default 2026). Same seed and today, same data.
          --today <yyyy-MM-dd>   What counts as today (default: the real date). Must be inside the semester.
          --start <yyyy-MM-dd>   Current semester start (default 2026-08-24).
          --end <yyyy-MM-dd>     Current semester end (default 2026-12-12).
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        var seed = 2026;
        var today = TimeProvider.System.GetLocalNow().Date;
        var start = DemoOptions.DefaultStart;
        var end = DemoOptions.DefaultEnd;
        bool replace = false, dryRun = false;
        string? csvPath = null;

        for (var i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            var ok = args[i] switch
            {
                "--replace" => replace = true,
                "--dry-run" => dryRun = true,
                "--appointments-out" => (csvPath = Next()) is not null,
                "--seed" => int.TryParse(Next(), out seed),
                "--today" => TryDate(Next(), out today),
                "--start" => TryDate(Next(), out start),
                "--end" => TryDate(Next(), out end),
                _ => false,
            };
            if (!ok)
            {
                return Fail($"Unknown option, or a missing or unreadable value: {args[i]}");
            }
        }

        var connection = Environment.GetEnvironmentVariable(ConnectionVariable);
        if (string.IsNullOrWhiteSpace(connection))
        {
            return Fail($"Set {ConnectionVariable} to the database to fill first.");
        }
        var password = Environment.GetEnvironmentVariable(PasswordVariable);
        if (string.IsNullOrWhiteSpace(password))
        {
            return Fail($"Set {PasswordVariable} to the password the demo PA accounts should share.");
        }

        DemoSite site;
        try
        {
            site = DemoSite.Create(new DemoSiteOptions(seed, today, start, end));
        }
        catch (ArgumentException ex)
        {
            return Fail(ex.Message);
        }

        try
        {
            var target = new SqlConnectionStringBuilder(connection);
            Console.WriteLine($"Database: {target.InitialCatalog} on {target.DataSource}");
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or KeyNotFoundException)
        {
            return Fail($"{ConnectionVariable} is not a SQL Server connection string.");
        }

        await using var provider = DemoSiteServices.Create(options => options.UseSqlServer(connection));
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        if (!await WaitForDatabaseAsync(db))
        {
            Console.Error.WriteLine("Could not connect to the database. Check the connection string and the server's firewall.");
            return 1;
        }
        var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
        if (pending.Count > 0)
        {
            Console.Error.WriteLine($"The database is missing {pending.Count} migration(s) ({string.Join(", ", pending)}). " +
                "Start the current version of the app against it once (it applies them), then run this again.");
            return 1;
        }

        DemoSiteResult result;
        try
        {
            var writer = new DemoSiteWriter(db, scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(), EasternTime());
            result = await writer.WriteAsync(site, password, replace, dryRun);
        }
        catch (DemoSiteBlockedException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }

        PrintSummary(site, result);
        Console.WriteLine(dryRun ? "Dry run: everything checked out and was rolled back. Nothing was saved." : "Saved to the database.");

        if (csvPath is not null)
        {
            var full = Path.GetFullPath(csvPath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, DemoSiteWriter.AppointmentsCsv(site)); // UTF-8, no BOM, like Navigate
            Console.WriteLine($"Wrote {full}");
        }
        return 0;
    }

    private static void PrintSummary(DemoSite site, DemoSiteResult result)
    {
        var (previous, current) = (site.Previous, site.Current);
        var observations = site.Observations;
        var sample = site.Observers.FirstOrDefault(o => o.HasAccount);

        Console.WriteLine();
        Console.WriteLine($"Semesters:     {previous.Name} ({previous.Start:M/d/yyyy} to {previous.End:M/d/yyyy}) and " +
            $"{current.Name} ({current.Start:M/d/yyyy} to {current.End:M/d/yyyy}); today {site.Options.Today:M/d/yyyy}, seed {site.Options.Seed}");
        Console.WriteLine($"Tutors:        {result.Tutors} ({site.Tutors.Count(t => !t.IsProgramAssistant && t.OnPrevious && t.OnCurrent)} on both rosters, " +
            $"{site.Tutors.Count(t => !t.IsProgramAssistant && !t.OnCurrent)} left after {previous.Name}, " +
            $"{site.Tutors.Count(t => t.Status == "New")} new)");
        Console.WriteLine($"PAs:           {result.ProgramAssistants} ({result.Accounts} on {current.Name}'s roster can sign in, e.g. {sample?.Email})");
        Console.WriteLine($"Observations:  {result.Observations}: " + string.Join(", ", observations
            .GroupBy(o => o.Status).OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.Key}")));
        Console.WriteLine($"Forms:         {result.Forms} submitted ({result.Corrections} corrected later), {result.Drafts} drafts");
        Console.WriteLine($"Appointments:  {result.Appointments} in the database, {site.Sessions.Count(s => !s.InDatabase)} more only in the CSV; " +
            $"{observations.Count(o => o.Status == ObservationStatus.Scheduled && o.Session is not null && o.StartsAt.Date > site.Options.Today.Date)} claimed ahead, " +
            $"{observations.Count(o => o.Status == ObservationStatus.Canceled && o.Session is { Canceled: false } s && s.StartsAt.Date > site.Options.Today.Date)} up for grabs");
        Console.WriteLine($"Activity:      {result.ActivityEntries} entries for {current.Name}");
        Console.WriteLine();
    }

    // Azure SQL serverless pauses when idle and takes up to a minute to resume.
    private static async Task<bool> WaitForDatabaseAsync(ApplicationDbContext db)
    {
        for (var attempt = 1; attempt <= 12; attempt++)
        {
            if (await db.Database.CanConnectAsync())
            {
                return true;
            }
            Console.WriteLine("Waiting for the database to wake up...");
            await Task.Delay(TimeSpan.FromSeconds(10));
        }
        return false;
    }

    // The app stores Eastern local times; Activity times are UTC.
    private static TimeZoneInfo EasternTime()
    {
        foreach (var id in new[] { "America/New_York", "Eastern Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
            }
        }
        return TimeZoneInfo.Local;
    }

    private static bool TryDate(string? text, out DateTime date) =>
        DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        Console.Error.WriteLine("Usage:");
        Console.Error.WriteLine(Usage);
        return 2;
    }
}
