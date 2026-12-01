using System.Globalization;
using TutorObservations.DemoData;

// Writes fake demo data for the hosted demo and for local testing. Fake people only.
//
//   dotnet run --project tools/TutorObservations.DemoData -- --out demo-data/demo-workbook.xlsx
//       --appointments-out demo-data/demo-appointments.csv --seed 2026
//       [--today 2026-11-10] [--start 2026-08-24] [--end 2026-12-12]
//
// Same --seed and --today give the same data. Pass --today when the file has to match one generated earlier.
//
// Or a whole site, with forms, PA accounts and two semesters, straight into a database (DemoSiteCommand):
//   dotnet run --project tools/TutorObservations.DemoData -- site [--replace] [--dry-run]

if (args.Length > 0 && args[0] == DemoSiteCommand.Name)
{
    return await DemoSiteCommand.RunAsync(args[1..]);
}

const string Usage = """
    Usage:
      dotnet run --project tools/TutorObservations.DemoData -- --out <workbook.xlsx> [options]
      dotnet run --project tools/TutorObservations.DemoData -- site [options]   (a whole site, straight into a database)

    Options:
      --appointments-out <file.csv>
                             Also write a matching fake Navigate appointments export (today + 21 days).
      --seed <n>            Random seed (default 2026). Same seed and today, same data.
      --today <yyyy-MM-dd>   What counts as today (default: the real date). Must be inside the semester.
      --start <yyyy-MM-dd>   Semester start (default 2026-08-24).
      --end <yyyy-MM-dd>     Semester end (default 2026-12-12).
    """;

string? outPath = null;
string? appointmentsPath = null;
var seed = 2026;
var today = TimeProvider.System.GetLocalNow().Date;
var start = DemoOptions.DefaultStart;
var end = DemoOptions.DefaultEnd;

for (var i = 0; i < args.Length; i++)
{
    string? Next() => i + 1 < args.Length ? args[++i] : null;
    var ok = args[i] switch
    {
        "--out" => (outPath = Next()) is not null,
        "--appointments-out" => (appointmentsPath = Next()) is not null,
        "--seed" => int.TryParse(Next(), out seed),
        "--today" => TryDate(Next(), out today),
        "--start" => TryDate(Next(), out start),
        "--end" => TryDate(Next(), out end),
        _ => false,
    };
    if (!ok)
    {
        return Fail($"Missing or unreadable value for {args[i]}.");
    }
}

if (outPath is null)
{
    return Fail("Missing --out.");
}

DemoRoster roster;
try
{
    roster = DemoRoster.Create(new DemoOptions(seed, today, start, end));
}
catch (ArgumentException ex)
{
    return Fail(ex.Message);
}

var fullPath = Path.GetFullPath(outPath);
Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
using (var xlsx = DemoWorkbookGenerator.Write(roster))
await using (var file = File.Create(fullPath))
{
    await xlsx.CopyToAsync(file);
}

var past = roster.Attempts.Where(a => a.StartsAt.Date < today).ToList();
Console.WriteLine($"Wrote {fullPath}");
Console.WriteLine($"  Seed {seed}, today {today:yyyy-MM-dd}, semester {start:yyyy-MM-dd} to {end:yyyy-MM-dd}");
Console.WriteLine($"  {roster.Tutors.Count} tutors ({roster.Tutors.Count(t => t.IsNew)} new), {roster.ProgramAssistants.Count} PAs");
Console.WriteLine($"  {roster.Attempts.Count} scheduling rows: {past.Count(a => a.Happened == true)} Yes, {past.Count(a => a.Happened == false)} No, " +
    $"{past.Count(a => a.Happened is null)} blank in the past, {roster.Attempts.Count - past.Count} coming up");
if (today < start.AddDays(35))
{
    Console.WriteLine("  Note: today is early in the semester, so some tracking grid views will be empty.");
}

if (appointmentsPath is not null)
{
    var appointments = DemoAppointmentsGenerator.Create(roster);
    var csvPath = Path.GetFullPath(appointmentsPath);
    Directory.CreateDirectory(Path.GetDirectoryName(csvPath)!);
    await File.WriteAllTextAsync(csvPath, DemoAppointmentsGenerator.ToCsv(appointments)); // UTF-8, no BOM, like Navigate

    Console.WriteLine($"Wrote {csvPath}");
    Console.WriteLine(appointments.Count == 0
        ? "  No appointments: no weekdays left in the semester after today."
        : $"  {appointments.Count} appointments, {today:M/d} to {appointments.Max(a => a.StartsAt):M/d}, " +
          $"for {appointments.Select(a => a.Tutor).Distinct().Count()} tutors");
}
return 0;

static bool TryDate(string? text, out DateTime date) =>
    DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    Console.Error.WriteLine(Usage);
    return 2;
}
