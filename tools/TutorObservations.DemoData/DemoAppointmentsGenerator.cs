using System.Globalization;
using System.Text;

namespace TutorObservations.DemoData;

// One appointment in the fake Navigate export.
public sealed record DemoAppointment(int Id, int StudentNumber, DemoTutor Tutor, DateTime StartsAt, DateTime EndsAt,
    string Course, string Location);

// Writes a fake Navigate appointments export for the same roster as the demo workbook, with the
// real export's header row. The mix is chosen so the claim rules have something to show:
//   * most appointments are for tutors who still need an observation and can be observed then (claimable);
//   * tutors whose last observation was under 14 days ago get some inside that gap (refused);
//   * a few are for tutors who already have both observations (refused);
//   * none are for PAs, who are not tutors in Navigate.
public static class DemoAppointmentsGenerator
{
    public const string Header = "Appointment ID,Student Name,Student Email,Tutor Username,Start Time,End Time,Course,Location";
    public const int DaysAhead = 21;
    public const int FirstId = 40001;

    private const int DaysBetween = 14;   // ObservationRules.DaysBetweenObservations in the web app
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    private static readonly string[] Courses =
    [
        "MATH 11010", "MATH 11012", "MATH 12002", "CHEM 10060", "CHEM 10061", "BSCI 10110",
        "PHY 13001", "ECON 22060", "ECON 22061", "STAT 14056", "ACCT 23020", "PSYC 11762",
    ];

    public static List<DemoAppointment> Create(DemoRoster roster)
    {
        var options = roster.Options;
        var today = options.Today.Date;
        var last = Min(options.SemesterEnd.Date, today.AddDays(DaysAhead));

        // Its own random stream, so adding appointments never changes the workbook for the same seed.
        var rng = new Random(unchecked(options.Seed * 7919 + 17));
        var drafts = new List<(DemoTutor Tutor, DateTime StartsAt, int Minutes)>();

        foreach (var tutor in roster.Tutors)
        {
            var days = new HashSet<DateTime>();   // one appointment per tutor per day
            void Add(DateTime from, DateTime to)
            {
                if (Weekday(rng, from, to, days) is { } day)
                {
                    // 9:00 AM to 5:30 PM on the half hour; 30 or 60 minutes, ending by 6 PM.
                    var startsAt = day.AddHours(9).AddMinutes(30 * rng.Next(18));
                    var minutes = startsAt.Hour == 17 && startsAt.Minute == 30 ? 30 : rng.Next(2) == 0 ? 30 : 60;
                    drafts.Add((tutor, startsAt, minutes));
                }
            }

            if (tutor.Observation2 is not null)
            {
                // Both done: a few appear, so Find a Session can show it refusing them.
                if (rng.Next(4) == 0)
                {
                    Add(today, last);
                }
                continue;
            }

            if (tutor.Observation1 is { } first && first.AddDays(DaysBetween) > today)
            {
                // Observed under 14 days ago: about half get one inside the gap (refused),
                // the rest one after it (claimable).
                if (rng.Next(2) == 0)
                {
                    Add(today, Min(last, first.AddDays(DaysBetween - 1)));
                }
                else
                {
                    Add(first.AddDays(DaysBetween), last);
                }
                continue;
            }

            // Still needs an observation and can have one now: one to three appointments.
            var count = 1 + rng.Next(3);
            for (var i = 0; i < count; i++)
            {
                Add(today, last);
            }
        }

        // Ids in time order, so the same seed and today always give the same id to the same appointment
        // (re-importing then updates rows instead of adding duplicates).
        return drafts
            .OrderBy(d => d.StartsAt).ThenBy(d => d.Tutor.User, StringComparer.Ordinal)
            .Select((d, i) => new DemoAppointment(
                FirstId + i,
                rng.Next(1000, 10000),
                d.Tutor,
                d.StartsAt,
                d.StartsAt.AddMinutes(d.Minutes),
                Courses[rng.Next(Courses.Length)],
                DemoRoster.Locations[rng.Next(DemoRoster.Locations.Count)]))
            .ToList();
    }

    // The export as Navigate writes it: header row, US dates and times, bare LF line endings, no BOM.
    // Student Name and Email are obviously fake; the importer never reads them anyway.
    public static string ToCsv(IEnumerable<DemoAppointment> appointments)
    {
        var csv = new StringBuilder(Header).Append('\n');
        foreach (var a in appointments)
        {
            string[] fields =
            [
                a.Id.ToString(CultureInfo.InvariantCulture),
                $"Student {a.StudentNumber:0000}",
                $"student{a.StudentNumber:0000}@example.edu",
                a.Tutor.User,
                a.StartsAt.ToString("M/d/yyyy h:mm tt", Us),
                a.EndsAt.ToString("M/d/yyyy h:mm tt", Us),
                a.Course,
                a.Location,
            ];
            csv.AppendJoin(',', fields.Select(Quote)).Append('\n');
        }
        return csv.ToString();
    }

    private static string Quote(string field) =>
        field.IndexOfAny([',', '"', '\n', '\r']) < 0 ? field : $"\"{field.Replace("\"", "\"\"")}\"";

    // A random weekday from..to (inclusive) not already used, or null if there is none.
    private static DateTime? Weekday(Random rng, DateTime from, DateTime to, HashSet<DateTime> taken)
    {
        var candidates = new List<DateTime>();
        for (var d = from.Date; d <= to.Date; d = d.AddDays(1))
        {
            if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !taken.Contains(d))
            {
                candidates.Add(d);
            }
        }
        if (candidates.Count == 0)
        {
            return null;
        }
        var pick = candidates[rng.Next(candidates.Count)];
        taken.Add(pick);
        return pick;
    }

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
}
