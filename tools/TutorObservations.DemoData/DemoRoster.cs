namespace TutorObservations.DemoData;

// Everything that decides the data set. Same options, same data: the seed drives every random choice
// and "today" decides what is in the past (with an outcome) and what is still coming up.
public sealed record DemoOptions(int Seed, DateTime Today, DateTime SemesterStart, DateTime SemesterEnd)
{
    // The README's Fall 2026 dates.
    public static readonly DateTime DefaultStart = new(2026, 8, 24);
    public static readonly DateTime DefaultEnd = new(2026, 12, 12);
}

public sealed record DemoProgramAssistant(string FirstName, string LastName, string Initials, string User)
{
    public string Name => $"{LastName}, {FirstName}";
}

// Observation1 / Observation2 are the dates the Tracking tab lists; each has a matching "Yes" row.
public sealed record DemoTutor(string FirstName, string LastName, string User, bool IsNew,
    DateTime? Observation1, DateTime? Observation2, string? Notes)
{
    public string Name => $"{LastName}, {FirstName}";
}

// One row of a monthly scheduling tab. Happened: true = "Yes", false = "No", null = blank.
public sealed record DemoAttempt(string ObserverInitials, DemoTutor Tutor, DateTime StartsAt,
    string Location, bool DropIn, bool? Happened)
{
    public bool IsVirtual => Location == DemoRoster.OnlineLocation;
}

// The fake people and their observation history, before it is written to any file.
public sealed class DemoRoster
{
    public const int ProgramAssistantCount = 24;
    public const int NewTutorCount = 40;
    public const int ReturningTutorCount = 50;

    public const string OnlineLocation = "Online";
    public static IReadOnlyList<string> Locations { get; } =
        ["CUE 112", "Library 2nd Floor", "Tri-Towers Rm 211", "Eastway Lounge", OnlineLocation];

    public required DemoOptions Options { get; init; }
    public List<DemoProgramAssistant> ProgramAssistants { get; } = [];
    public List<DemoTutor> Tutors { get; } = [];
    public List<DemoAttempt> Attempts { get; } = [];   // in date order

    public static DemoRoster Create(DemoOptions options)
    {
        if (options.SemesterEnd.Date < options.SemesterStart.Date)
        {
            throw new ArgumentException("The semester ends before it starts.");
        }
        if (options.Today.Date < options.SemesterStart.Date || options.Today.Date > options.SemesterEnd.Date)
        {
            throw new ArgumentException(
                $"Today ({options.Today:yyyy-MM-dd}) is outside the semester ({options.SemesterStart:yyyy-MM-dd} to {options.SemesterEnd:yyyy-MM-dd}).");
        }
        return new Builder(options).Build();
    }

    // Where a tutor is in the semester, as of today.
    private enum Story
    {
        NoneYet,        // nothing completed (possibly some "No" or blank attempts)
        FirstRecent,    // Obs 1 done less than 14 days ago, so Obs 2 is not due yet
        SecondDue,      // Obs 1 done 14+ days ago, Obs 2 still needed
        BothDone,       // Obs 1 and Obs 2 done, at least 14 days apart
    }

    private sealed class Builder(DemoOptions options)
    {
        private const int DaysBetween = 14;   // ObservationRules.DaysBetweenObservations in the web app

        private readonly Random rng = new(options.Seed);
        private readonly DateTime start = options.SemesterStart.Date;
        private readonly DateTime end = options.SemesterEnd.Date;
        private readonly DateTime today = options.Today.Date;
        private readonly HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> users = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<(string Initials, DateTime StartsAt)> busy = [];

        public DemoRoster Build()
        {
            var roster = new DemoRoster { Options = options };

            var initials = new HashSet<string>();
            for (var i = 0; i < ProgramAssistantCount; i++)
            {
                var (first, last) = NewName();
                roster.ProgramAssistants.Add(new DemoProgramAssistant(first, last, UniqueInitials(first, last, initials), UniqueUser(first, last)));
            }

            // Exact story counts for each group, so every view on the tracking grid has someone in it.
            var stories = Stories(NewTutorCount, isNew: true).Concat(Stories(ReturningTutorCount, isNew: false)).ToList();
            Shuffle(stories);
            foreach (var (isNew, story) in stories)
            {
                AddTutor(roster, isNew, story);
            }

            roster.Attempts.Sort((a, b) => a.StartsAt.CompareTo(b.StartsAt));
            return roster;
        }

        // About 30% none yet, 15% Obs 1 recent, 30% Obs 2 due, 25% both done.
        private static IEnumerable<(bool IsNew, Story Story)> Stories(int count, bool isNew)
        {
            var none = count * 30 / 100;
            var recent = count * 15 / 100;
            var due = count * 30 / 100;
            var both = count - none - recent - due;
            return Enumerable.Repeat(Story.NoneYet, none)
                .Concat(Enumerable.Repeat(Story.FirstRecent, recent))
                .Concat(Enumerable.Repeat(Story.SecondDue, due))
                .Concat(Enumerable.Repeat(Story.BothDone, both))
                .Select(s => (isNew, s));
        }

        private void AddTutor(DemoRoster roster, bool isNew, Story story)
        {
            var (first, last) = NewName();
            var user = UniqueUser(first, last);
            var notes = rng.Next(10) == 0 ? DemoNames.Notes[rng.Next(DemoNames.Notes.Length)] : null;
            var days = new HashSet<DateTime>();   // at most one row per tutor per day
            var yesterday = today.AddDays(-1);

            // When "today" is early in the semester a story may not fit; it then falls back to an
            // earlier one (no Obs 2 date means Obs 2 due, no Obs 1 date means none yet).
            DateTime? obs1 = story switch
            {
                Story.FirstRecent => Weekday(Max(start, today.AddDays(-(DaysBetween - 1))), yesterday, days),
                Story.SecondDue => Weekday(start, today.AddDays(-DaysBetween), days),
                Story.BothDone => Weekday(start, today.AddDays(-(DaysBetween + 1)), days),
                _ => null,
            };
            DateTime? obs2 = story == Story.BothDone && obs1 is { } o1
                ? Weekday(o1.AddDays(DaysBetween), yesterday, days)
                : null;

            var tutor = new DemoTutor(first, last, user, isNew, obs1, obs2, notes);
            roster.Tutors.Add(tutor);

            foreach (var date in new[] { obs1, obs2 }.OfType<DateTime>())
            {
                AddAttempt(roster, tutor, date, happened: true);
            }

            // Attempts that did not happen ("No") or were never filled in (blank), about 2 to 1.
            // Never on an Observ 1/2 day, so the Tracking tab and the scheduling tabs always agree.
            var failed = story == Story.NoneYet ? 1 + rng.Next(2) : rng.Next(2);
            for (var i = 0; i < failed; i++)
            {
                var date = obs1 is not { } firstDone
                    ? Weekday(start, yesterday, days)
                    : obs2 is null && rng.Next(2) == 0
                        ? Weekday(firstDone.AddDays(DaysBetween), yesterday, days)   // a missed try at Obs 2
                        : Weekday(start, firstDone.AddDays(-1), days);                // a missed try at Obs 1
                if (date is { } d)
                {
                    AddAttempt(roster, tutor, d, happened: rng.Next(3) == 0 ? null : false);
                }
            }

            // About a quarter of the tutors who can be observed now already have one booked in the next two weeks.
            var canBeObservedNow = obs1 is null || (obs2 is null && obs1 <= today.AddDays(-DaysBetween));
            if (canBeObservedNow && rng.Next(4) == 0
                && Weekday(today.AddDays(1), Min(end, today.AddDays(DaysBetween)), days) is { } upcoming)
            {
                AddAttempt(roster, tutor, upcoming, happened: null);
            }
        }

        private void AddAttempt(DemoRoster roster, DemoTutor tutor, DateTime date, bool? happened)
        {
            // 9:00 AM to 5:30 PM on the half hour, so an hour-long session ends by 6:30 at the latest.
            var startsAt = date.AddHours(9).AddMinutes(30 * rng.Next(18));

            // Pick a PA who is free at that time.
            var pa = roster.ProgramAssistants[rng.Next(roster.ProgramAssistants.Count)];
            for (var tries = 0; tries < 20 && !busy.Add((pa.Initials, startsAt)); tries++)
            {
                pa = roster.ProgramAssistants[rng.Next(roster.ProgramAssistants.Count)];
            }

            roster.Attempts.Add(new DemoAttempt(
                pa.Initials,
                tutor,
                startsAt,
                Locations[rng.Next(Locations.Count)],
                DropIn: rng.Next(100) < 15,
                happened));
        }

        // A random weekday from..to (inclusive) the tutor has no row on yet, or null if there is none.
        private DateTime? Weekday(DateTime from, DateTime to, HashSet<DateTime> taken)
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

        private (string First, string Last) NewName()
        {
            while (true)
            {
                var first = DemoNames.First[rng.Next(DemoNames.First.Length)];
                var last = DemoNames.Last[rng.Next(DemoNames.Last.Length)];
                if (names.Add($"{last}, {first}"))
                {
                    return (first, last);
                }
            }
        }

        // First initial + last name, lower case, with a digit added when it is taken (jsmith, jsmith2, ...).
        private string UniqueUser(string first, string last)
        {
            var baseName = (first[..1] + last).ToLowerInvariant();
            if (users.Add(baseName))
            {
                return baseName;
            }
            for (var n = 2; ; n++)
            {
                if (users.Add($"{baseName}{n}"))
                {
                    return $"{baseName}{n}";
                }
            }
        }

        // Two letters when free, otherwise three (first, a middle letter, last).
        private static string UniqueInitials(string first, string last, HashSet<string> taken)
        {
            var f = char.ToUpperInvariant(first[0]);
            var l = char.ToUpperInvariant(last[0]);
            IEnumerable<string> candidates =
            [
                $"{f}{l}",
                $"{f}{l}{char.ToUpperInvariant(last[1])}",
                $"{f}{char.ToUpperInvariant(first[1])}{l}",
                .. Enumerable.Range('A', 26).Select(m => $"{f}{(char)m}{l}"),
            ];
            return candidates.First(taken.Add);
        }

        private void Shuffle<T>(List<T> items)
        {
            for (var i = items.Count - 1; i > 0; i--)
            {
                var j = rng.Next(i + 1);
                (items[i], items[j]) = (items[j], items[i]);
            }
        }

        private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;
        private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
    }
}
