using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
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
          --local                Your local database instead: the web project's user-secrets give the connection
                                 string (ConnectionStrings:DefaultConnection) and the password (DevAccounts:Password,
                                 unless {PasswordVariable} is set). Creates the database, migrations and roles if needed.
                                 Refuses a server that isn't on this machine.
          --replace              Delete the tutors, PAs, observations, forms, appointments, locations, semesters
                                 and demo PA accounts already there first. Other accounts stay.
          --dry-run              Do everything, then roll it back. Nothing is saved.
          --appointments-out <file.csv>
                                 Also write the coming appointments as a Navigate export, to try Import Appointments.
          --seed <n>             Random seed (default 2026). Same seed and today, same data.
          --today <yyyy-MM-dd>   What counts as today (default: the real date). Must be inside the semester.
          --start <yyyy-MM-dd>   Current semester start. With --end; by default the semester follows today
          --end <yyyy-MM-dd>     (see DemoSiteOptions.ForToday), so the demo works on any day of the year.
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        var seed = 2026;
        var today = TimeProvider.System.GetLocalNow().Date;
        DateTime? start = null, end = null;
        bool replace = false, dryRun = false, local = false;
        string? csvPath = null;

        for (var i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            DateTime date;
            var ok = args[i] switch
            {
                "--local" => local = true,
                "--replace" => replace = true,
                "--dry-run" => dryRun = true,
                "--appointments-out" => (csvPath = Next()) is not null,
                "--seed" => int.TryParse(Next(), out seed),
                "--today" => TryDate(Next(), out today),
                "--start" => TryDate(Next(), out date) && (start = date) is not null,
                "--end" => TryDate(Next(), out date) && (end = date) is not null,
                _ => false,
            };
            if (!ok)
            {
                return Fail($"Unknown option, or a missing or unreadable value: {args[i]}");
            }
        }
        if (start is null != end is null)
        {
            return Fail("Give --start and --end together, or neither.");
        }

        string? connection, password = Environment.GetEnvironmentVariable(PasswordVariable);
        if (local)
        {
            // Only the user-secrets: a connection string left in the environment could be the live site's.
            var secrets = new ConfigurationBuilder().AddUserSecrets(typeof(ApplicationDbContext).Assembly, optional: true).Build();
            connection = secrets["ConnectionStrings:DefaultConnection"];
            if (string.IsNullOrWhiteSpace(password)) password = secrets["DevAccounts:Password"];
            if (string.IsNullOrWhiteSpace(connection) || string.IsNullOrWhiteSpace(password))
            {
                return Fail("Set ConnectionStrings:DefaultConnection and DevAccounts:Password in the web project's user-secrets first (see the README).");
            }
        }
        else
        {
            connection = Environment.GetEnvironmentVariable(ConnectionVariable);
            if (string.IsNullOrWhiteSpace(connection))
            {
                return Fail($"Set {ConnectionVariable} to the database to fill first, or use --local.");
            }
            if (string.IsNullOrWhiteSpace(password))
            {
                return Fail($"Set {PasswordVariable} to the password the demo PA accounts should share.");
            }
        }

        DemoSite site;
        try
        {
            site = DemoSite.Create(start is { } s && end is { } e
                ? new DemoSiteOptions(seed, today, s, e)
                : DemoSiteOptions.ForToday(seed, today));
        }
        catch (ArgumentException ex)
        {
            return Fail(ex.Message);
        }

        try
        {
            var target = new SqlConnectionStringBuilder(connection);
            Console.WriteLine($"Database: {target.InitialCatalog} on {target.DataSource}");
            if (local && !IsThisMachine(target.DataSource))
            {
                Console.Error.WriteLine($"--local only fills a database on this machine, not {target.DataSource}.");
                return 1;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or KeyNotFoundException)
        {
            return Fail("The connection string is not a SQL Server connection string.");
        }

        await using var provider = DemoSiteServices.Create(options => options.UseSqlServer(connection));
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        if (local)
        {
            // What the app's first start does: the database, its migrations and the roles. The three dev
            // accounts are still made by the app when it starts.
            Console.WriteLine("Applying migrations...");
            await db.Database.MigrateAsync();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            foreach (var role in Roles.All)
            {
                if (!await roles.RoleExistsAsync(role)) await roles.CreateAsync(new IdentityRole(role));
            }
        }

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

    private static bool IsThisMachine(string dataSource)
    {
        var server = dataSource.Replace("tcp:", "", StringComparison.OrdinalIgnoreCase).Split(',', '\\')[0].Trim();
        return server is "." or "127.0.0.1" or "::1" or "[::1]"
            || server.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || server.StartsWith("(localdb)", StringComparison.OrdinalIgnoreCase);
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
