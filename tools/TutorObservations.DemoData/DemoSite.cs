using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Scheduling;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.DemoData;

// A whole fake site, written straight into a database by DemoSiteWriter: the current semester up to
// "today" and the finished one before it, with roster changes between them, PAs with sign-in accounts
// and availability, a filled-in form for every completed observation (a few drafts, a few corrected
// after they were submitted), and Navigate appointments that are open, claimed, released or cancelled.
// Fake people only. The same options always give the same site.

public sealed record DemoSemester(string Name, DateTime Start, DateTime End);

public sealed record DemoSiteOptions(int Seed, DateTime Today, DateTime SemesterStart, DateTime SemesterEnd)
{
    public DemoSemester Current => new(NameOf(SemesterStart), SemesterStart.Date, SemesterEnd.Date);

    // Spring before a fall (or summer), the previous fall before a spring.
    public DemoSemester Previous => SemesterStart.Month >= 6
        ? new($"Spring {SemesterStart.Year}", new DateTime(SemesterStart.Year, 1, 20), new DateTime(SemesterStart.Year, 5, 9))
        : new($"Fall {SemesterStart.Year - 1}", new DateTime(SemesterStart.Year - 1, 8, 24), new DateTime(SemesterStart.Year - 1, 12, 12));

    // The semester for a demo made on `today`: spring (1/20 to 5/9) or fall (8/24 to 12/12) when today is
    // at least six weeks into it, so there is a history to show. Otherwise (early in a term, or between
    // terms) a made-up one that began 14 weeks ago and ends in two, so any day gives a full, live demo.
    public static DemoSiteOptions ForToday(int seed, DateTime today)
    {
        today = today.Date;
        (DateTime Start, DateTime End)[] terms =
        [
            (new DateTime(today.Year, 1, 20), new DateTime(today.Year, 5, 9)),
            (new DateTime(today.Year, 8, 24), new DateTime(today.Year, 12, 12)),
        ];
        foreach (var (start, end) in terms)
        {
            if (today >= start.AddDays(42) && today <= end)
            {
                return new DemoSiteOptions(seed, today, start, end);
            }
        }
        return new DemoSiteOptions(seed, today, today.AddDays(-98), today.AddDays(14));
    }

    private static string NameOf(DateTime start) => start.Month switch
    {
        >= 8 => $"Fall {start.Year}",
        >= 6 => $"Summer {start.Year}",
        _ => $"Spring {start.Year}",
    };
}

// One row of the tutor list. PAs are on it too, with Status "PA", as the workbook import does.
public sealed class DemoTutorRow
{
    public required string FirstName { get; init; }
    public required string LastName { get; init; }
    public required string User { get; init; }
    public string? Status { get; init; }          // "New", "PA" or null (returning)
    public string? Notes { get; set; }
    public bool OnPrevious { get; init; }
    public bool OnCurrent { get; init; }
    public bool IsProgramAssistant => Status == ObservationRules.StatusPa;
    public string Name => $"{LastName}, {FirstName}";
}

// A PA who observes. The ones on the current roster get a sign-in account.
public sealed class DemoObserverRow
{
    public required DemoTutorRow Person { get; init; }
    public required string Initials { get; init; }
    public bool HasAccount => Person.OnCurrent;
    public string Email => $"{Person.User}@{DemoSite.EmailDomain}";
    public string DisplayName => $"{Person.FirstName} {Person.LastName}";
    public List<(DayOfWeek Day, TimeOnly From, TimeOnly To)> Availability { get; } = [];
}

// One appointment from the (fake) Navigate export.
public sealed class DemoSessionRow
{
    public int Id { get; set; }                   // the Navigate appointment id, set once all exist
    public required DemoTutorRow Tutor { get; init; }
    public required DateTime StartsAt { get; init; }
    public required DateTime EndsAt { get; init; }
    public required string Course { get; init; }
    public required string Location { get; init; }
    public bool Canceled { get; set; }            // cancelled in Navigate by the student or tutor
    public bool InDatabase { get; set; } = true;  // false: only in the CSV, so re-importing it adds some
}

public sealed class DemoObservationRow
{
    public required DemoSemester Semester { get; init; }
    public required DemoTutorRow Tutor { get; init; }
    public required DemoObserverRow Observer { get; set; }
    public required DateTime StartsAt { get; init; }
    public required string Location { get; init; }
    public required string Course { get; init; }
    public ObservationStatus Status { get; set; }
    public int? Number { get; set; }
    public bool DropIn { get; set; }
    public string? Notes { get; set; }
    public DemoSessionRow? Session { get; set; }
    public DateTime? ClaimedAt { get; set; }      // when the observer claimed the appointment
    public DateTime? ClosedAt { get; set; }       // when it was released, cancelled or marked a no-show
    public DemoForm? Form { get; set; }
    public MeetingType MeetingType => Location == DemoRoster.OnlineLocation ? MeetingType.Virtual : MeetingType.InPerson;
}

// The filled-in form. Ratings and Tasks follow RubricData.Rows and RubricData.Tasks.
public sealed class DemoForm
{
    public bool Submitted { get; set; }
    public DateTime SavedAt { get; set; }          // submitted, or the last draft save
    public string Subject { get; set; } = "";
    public string Location { get; set; } = "";
    public int? StudentCount { get; set; }
    public bool NametagWorn { get; set; }
    public string Summary { get; set; } = "";
    public string?[] Tasks { get; set; } = new string?[RubricData.Tasks.Length];
    public int?[] Ratings { get; set; } = new int?[RubricData.Rows.Length];
    public DateTime? PostMeetingDate { get; set; }
    public string DidWell { get; set; } = "";
    public string CouldImprove { get; set; } = "";
    public string Goal { get; set; } = "";
    public string ActionStep1 { get; set; } = "";
    public string ActionStep2 { get; set; } = "";

    // Changes made after it was submitted, oldest first. Before is the form as it was until then.
    public List<DemoCorrection> Corrections { get; } = [];

    public DemoForm Clone()
    {
        var copy = (DemoForm)MemberwiseClone();
        copy.Tasks = (string?[])Tasks.Clone();
        copy.Ratings = (int?[])Ratings.Clone();
        return copy;
    }
}

public sealed record DemoCorrection(DateTime At, bool ByAdmin, DemoForm Before);

public sealed class DemoSite
{
    // Demo PA accounts use this domain, so --replace can find and remove them again. RFC 2606.
    public const string EmailDomain = "demo.example.com";
    public const int FirstAppointmentId = 50001;

    public static readonly string[] Courses =
    [
        "MATH 11010", "MATH 11012", "MATH 12002", "CHEM 10060", "CHEM 10061", "BSCI 10110",
        "PHY 13001", "ECON 22060", "ECON 22061", "STAT 14056", "ACCT 23020", "PSYC 11762",
    ];

    public required DemoSiteOptions Options { get; init; }
    public DemoSemester Previous => Options.Previous;
    public DemoSemester Current => Options.Current;
    public List<DemoTutorRow> Tutors { get; } = [];
    public List<DemoObserverRow> Observers { get; } = [];
    public List<DemoSessionRow> Sessions { get; } = [];
    public List<DemoObservationRow> Observations { get; } = [];

    public static DemoSite Create(DemoSiteOptions options)
    {
        var (previous, current) = (options.Previous, options.Current);
        if (current.End < current.Start)
        {
            throw new ArgumentException("The semester ends before it starts.");
        }
        if (options.Today.Date < current.Start || options.Today.Date > current.End)
        {
            throw new ArgumentException(
                $"Today ({options.Today:yyyy-MM-dd}) is outside the semester ({current.Start:yyyy-MM-dd} to {current.End:yyyy-MM-dd}).");
        }
        if (previous.End >= current.Start)
        {
            throw new ArgumentException($"The semester must start after {previous.Name} ends ({previous.End:yyyy-MM-dd}).");
        }
        return new Builder(options).Build();
    }

    private enum PastStory { Both, One, None }

    // Where a tutor is in the current semester, as of today (as in DemoRoster).
    private enum Story { NoneYet, FirstRecent, SecondDue, BothDone }

    private sealed class Builder(DemoSiteOptions options)
    {
        private const int DaysBetween = ObservationRules.DaysBetweenObservations;
        private const int AppointmentDaysBack = 28;    // how far back the Navigate imports go
        private const int AppointmentDaysAhead = 21;

        private static readonly string[] CancelReasons =
        [
            "Tutor called out sick that day.",
            "Observer had a schedule conflict.",
            "Room was double-booked; will reschedule.",
            "Tutor's shift was moved.",
        ];

        private static readonly string[] ReleaseReasons =
        [
            "I have an exam that afternoon. Can someone else take it?",
            "Schedule conflict with a class meeting.",
            "Out sick, sorry!",
            "Double-booked myself. Releasing this one.",
            "Car trouble, can't make it to campus.",
        ];

        private readonly Random rng = new(options.Seed);
        private readonly DateTime today = options.Today.Date;
        private readonly DemoSemester previous = options.Previous;
        private readonly DemoSemester current = options.Current;
        private readonly HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> users = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> initials = [];
        private readonly HashSet<(DemoObserverRow, DateTime)> observerBusy = [];
        private readonly Dictionary<DemoTutorRow, HashSet<DateTime>> tutorDays = [];
        private readonly Dictionary<DemoTutorRow, double> skill = [];
        private readonly HashSet<DemoTutorRow> liveClaim = [];     // has a Scheduled claim (one per tutor)
        private readonly HashSet<DemoTutorRow> booked = [];        // has any Scheduled observation
        private readonly DemoSite site = new() { Options = options };

        private DateTime Yesterday => today.AddDays(-1);
        private DateTime NavigateFrom => Max(current.Start, today.AddDays(-AppointmentDaysBack));
        private DateTime LastAppointmentDay => Min(current.End, today.AddDays(AppointmentDaysAhead));
        private List<DemoObserverRow> PreviousObservers => site.Observers.Where(o => o.Person.OnPrevious).ToList();
        private List<DemoObserverRow> CurrentObservers => site.Observers.Where(o => o.Person.OnCurrent).ToList();

        public DemoSite Build()
        {
            // PAs: most stay, a few leave after the previous semester, two start this one.
            AddObservers(22, onPrevious: true, onCurrent: true);
            AddObservers(4, onPrevious: true, onCurrent: false);
            AddObservers(2, onPrevious: false, onCurrent: true);

            // Tutors: 50 return, 30 left after the previous semester, 40 are new this one.
            AddTutors(50, onPrevious: true, onCurrent: true, status: null);
            foreach (var tutor in AddTutors(30, onPrevious: true, onCurrent: false, status: null))
            {
                tutor.Notes = rng.Next(10) switch
                {
                    < 4 => $"Graduated after {previous.Name}",
                    < 6 => "Not tutoring this term",
                    _ => null,
                };
            }
            AddTutors(40, onPrevious: false, onCurrent: true, status: ObservationRules.StatusNew);

            foreach (var tutor in site.Tutors)
            {
                skill[tutor] = 2.2 + rng.NextDouble() * 1.6;
            }

            var pastStories = Assign(site.Tutors.Where(t => t.OnPrevious && !t.IsProgramAssistant).ToList(),
                [(PastStory.Both, 65), (PastStory.One, 20), (PastStory.None, 15)]);
            foreach (var (tutor, story) in pastStories)
            {
                PreviousSemester(tutor, story);
            }

            var stories = Assign(site.Tutors.Where(t => t.OnCurrent && !t.IsProgramAssistant).ToList(),
                [(Story.NoneYet, 30), (Story.FirstRecent, 15), (Story.SecondDue, 30), (Story.BothDone, 25)]);
            foreach (var (tutor, story) in stories)
            {
                CurrentSemester(tutor, story);
            }

            var canBeObserved = stories.Where(s => s.Item2 is Story.NoneYet or Story.SecondDue).Select(s => s.Item1).ToList();
            Shuffle(canBeObserved);
            NotClosedYet(canBeObserved.Take(3));
            Drafts(canBeObserved.Skip(3).Take(4));
            Appointments();
            Number();
            Forms();
            Corrections();
            Availability();

            var id = FirstAppointmentId;
            foreach (var session in site.Sessions.OrderBy(s => s.StartsAt).ThenBy(s => s.Tutor.User, StringComparer.Ordinal))
            {
                session.Id = id++;
            }
            site.Sessions.Sort((a, b) => a.Id.CompareTo(b.Id));
            site.Observations.Sort((a, b) => a.StartsAt.CompareTo(b.StartsAt));
            return site;
        }

        private void AddObservers(int count, bool onPrevious, bool onCurrent)
        {
            for (var i = 0; i < count; i++)
            {
                var (first, last) = NewName();
                var person = new DemoTutorRow
                {
                    FirstName = first, LastName = last, User = UniqueUser(first, last),
                    Status = ObservationRules.StatusPa, OnPrevious = onPrevious, OnCurrent = onCurrent,
                };
                site.Tutors.Add(person);
                site.Observers.Add(new DemoObserverRow { Person = person, Initials = UniqueInitials(first, last) });
            }
        }

        private List<DemoTutorRow> AddTutors(int count, bool onPrevious, bool onCurrent, string? status)
        {
            var added = new List<DemoTutorRow>();
            for (var i = 0; i < count; i++)
            {
                var (first, last) = NewName();
                var tutor = new DemoTutorRow
                {
                    FirstName = first, LastName = last, User = UniqueUser(first, last), Status = status,
                    OnPrevious = onPrevious, OnCurrent = onCurrent,
                    Notes = onCurrent && rng.Next(10) == 0 ? DemoNames.Notes[rng.Next(DemoNames.Notes.Length)] : null,
                };
                site.Tutors.Add(tutor);
                added.Add(tutor);
            }
            return added;
        }

        // The previous semester is over: every observation in it has its outcome.
        private void PreviousSemester(DemoTutorRow tutor, PastStory story)
        {
            var days = DaysOf(tutor);
            var from = previous.Start.AddDays(7);
            var last = previous.End.AddDays(-3);

            DateTime? first = story == PastStory.None ? null : Weekday(from, last.AddDays(-(DaysBetween + 7)), days);
            DateTime? second = story == PastStory.Both && first is { } f ? Weekday(f.AddDays(DaysBetween), last, days) : null;
            foreach (var date in new[] { first, second }.OfType<DateTime>())
            {
                AddObservation(previous, tutor, date, ObservationStatus.Completed, PreviousObservers);
            }

            var missed = story == PastStory.None ? 1 + rng.Next(2) : rng.Next(2);
            for (var i = 0; i < missed; i++)
            {
                if (Weekday(from, last, days) is { } date)
                {
                    var observation = AddObservation(previous, tutor, date, ObservationStatus.Canceled, PreviousObservers);
                    Miss(observation);
                }
            }
        }

        private void CurrentSemester(DemoTutorRow tutor, Story story)
        {
            var days = DaysOf(tutor);
            var from = current.Start.AddDays(7);

            // When "today" is early in the semester a story may not fit; it then falls back to an
            // earlier one, as in DemoRoster.
            DateTime? obs1 = story switch
            {
                Story.FirstRecent => Weekday(Max(from, today.AddDays(-(DaysBetween - 1))), Yesterday, days),
                Story.SecondDue => Weekday(from, today.AddDays(-DaysBetween), days),
                Story.BothDone => Weekday(from, today.AddDays(-(DaysBetween + 1)), days),
                _ => null,
            };
            DateTime? obs2 = story == Story.BothDone && obs1 is { } o1 ? Weekday(o1.AddDays(DaysBetween), Yesterday, days) : null;

            foreach (var date in new[] { obs1, obs2 }.OfType<DateTime>())
            {
                var observation = AddObservation(current, tutor, date, ObservationStatus.Completed, CurrentObservers);
                // Since the Navigate imports began, most observations come from a claimed appointment.
                if (date >= NavigateFrom && rng.Next(100) < 60)
                {
                    Claimed(observation, claimedAt: Max(NavigateFrom.AddDays(-7), date.AddDays(-(2 + rng.Next(5)))));
                }
            }

            // Tries that did not happen, never on an Observ 1/2 day.
            var missed = story == Story.NoneYet ? 1 + rng.Next(2) : rng.Next(2);
            for (var i = 0; i < missed; i++)
            {
                var date = obs1 is not { } done
                    ? Weekday(from, Yesterday, days)
                    : obs2 is null && rng.Next(2) == 0
                        ? Weekday(done.AddDays(DaysBetween), Yesterday, days)
                        : Weekday(from, done.AddDays(-1), days);
                if (date is not { } d)
                {
                    continue;
                }

                var observation = AddObservation(current, tutor, d, ObservationStatus.Canceled, CurrentObservers);
                if (d >= NavigateFrom && rng.Next(2) == 0)
                {
                    Claimed(observation, claimedAt: Max(NavigateFrom.AddDays(-7), d.AddDays(-(2 + rng.Next(5)))));
                    if (rng.Next(2) == 0)
                    {
                        // The student cancelled in Navigate, and the observer marked it.
                        observation.Session!.Canceled = true;
                        observation.Notes = SchedulingService.AppointmentCancelledReason;
                        observation.ClosedAt = observation.StartsAt.AddHours(-(2 + rng.Next(20)));
                        continue;
                    }
                }
                Miss(observation);
            }
        }

        // A missed try: called off with a reason, or the tutor or tutee didn't turn up.
        private void Miss(DemoObservationRow observation)
        {
            if (rng.Next(5) < 2)
            {
                observation.Status = ObservationStatus.NoShow;
                observation.ClosedAt = observation.StartsAt.AddMinutes(30 + 30 * rng.Next(8));
            }
            else
            {
                observation.Status = ObservationStatus.Canceled;
                observation.Notes = CancelReasons[rng.Next(CancelReasons.Length)];
                observation.ClosedAt = observation.StartsAt.AddHours(-(3 + rng.Next(30)));
            }
        }

        // Booked by hand in the past few days, with no outcome recorded yet.
        private void NotClosedYet(IEnumerable<DemoTutorRow> tutors)
        {
            foreach (var tutor in tutors)
            {
                if (Weekday(today.AddDays(-5), today.AddDays(-2), DaysOf(tutor)) is { } date)
                {
                    AddObservation(current, tutor, date, ObservationStatus.Scheduled, CurrentObservers);
                    booked.Add(tutor);
                }
            }
        }

        // Observed in the last few days; the observer has started the form but not submitted it.
        private void Drafts(IEnumerable<DemoTutorRow> tutors)
        {
            foreach (var tutor in tutors)
            {
                if (Weekday(today.AddDays(-6), Yesterday, DaysOf(tutor)) is not { } date)
                {
                    continue;
                }
                var observation = AddObservation(current, tutor, date, ObservationStatus.Scheduled, CurrentObservers);
                if (date >= NavigateFrom && rng.Next(2) == 0)
                {
                    Claimed(observation, claimedAt: Max(NavigateFrom.AddDays(-7), date.AddDays(-(2 + rng.Next(4)))));
                    liveClaim.Add(tutor);
                }
                observation.Form = DemoFeedback.Draft(rng, observation, skill[tutor]);
                booked.Add(tutor);
            }
        }

        // Navigate appointments: some history, and the coming weeks with claims, releases and cancellations.
        private void Appointments()
        {
            var tutors = site.Tutors.Where(t => t.OnCurrent && !t.IsProgramAssistant).ToList();
            var upcoming = new List<DemoSessionRow>();

            foreach (var tutor in tutors)
            {
                var days = DaysOf(tutor);
                if (rng.Next(100) < 40 && Weekday(NavigateFrom, Yesterday, days) is { } past)
                {
                    AddSession(tutor, past);
                }

                var completed = Completed(tutor);
                void Upcoming(DateTime from, DateTime to)
                {
                    if (Weekday(from, to, days) is { } day)
                    {
                        upcoming.Add(AddSession(tutor, day));
                    }
                }

                if (completed.Count >= 2)
                {
                    // Both done: a few appear anyway, so Find a Session can show it refusing them.
                    if (rng.Next(4) == 0) Upcoming(today, LastAppointmentDay);
                }
                else if (completed.Count == 1 && completed[0].AddDays(DaysBetween) > today)
                {
                    // Observed under 14 days ago: some inside the gap (refused), some after it.
                    if (rng.Next(2) == 0) Upcoming(today, Min(LastAppointmentDay, completed[0].AddDays(DaysBetween - 1)));
                    else Upcoming(completed[0].AddDays(DaysBetween), LastAppointmentDay);
                }
                else
                {
                    var count = 1 + rng.Next(3);
                    for (var i = 0; i < count; i++) Upcoming(today, LastAppointmentDay);
                }
            }

            // Only appointments after today, for a tutor who can be observed then, can be claimed.
            var claimable = upcoming
                .Where(s => s.StartsAt.Date > today && CanBeObservedOn(s.Tutor, s.StartsAt) && !booked.Contains(s.Tutor))
                .GroupBy(s => s.Tutor)
                .Select(g => g.OrderBy(s => s.StartsAt).First())
                .ToList();
            Shuffle(claimable);

            var claims = claimable.Count * 35 / 100;
            var releases = Math.Min(5, claimable.Count - claims);
            foreach (var session in claimable.Take(claims))
            {
                var observation = ClaimUpcoming(session);
                liveClaim.Add(session.Tutor);
                booked.Add(session.Tutor);
                observation.Status = ObservationStatus.Scheduled;
            }

            // Released: claimed, then given back with a reason. Nobody has taken them yet: up for grabs.
            foreach (var session in claimable.Skip(claims).Take(releases))
            {
                var observation = ClaimUpcoming(session);
                observation.Status = ObservationStatus.Canceled;
                observation.Notes = ReleaseReasons[rng.Next(ReleaseReasons.Length)];
                observation.ClosedAt = Min(observation.ClaimedAt!.Value.AddDays(1 + rng.Next(2)), Yesterday.AddHours(17));
            }

            // Cancelled in Navigate: one that had been claimed, and a few nobody had.
            if (site.Observations.FirstOrDefault(o => o.Status == ObservationStatus.Scheduled && o.Session is { } s
                    && s.StartsAt.Date > today && o.Form is null) is { } claimed)
            {
                claimed.Session!.Canceled = true;
                claimed.Status = ObservationStatus.Canceled;
                claimed.Notes = SchedulingService.AppointmentCancelledReason;
                claimed.ClosedAt = Min(claimed.ClaimedAt!.Value.AddDays(1), Yesterday.AddHours(15));
                liveClaim.Remove(claimed.Tutor);
                booked.Remove(claimed.Tutor);
            }

            var taken = site.Observations.Where(o => o.Session is not null).Select(o => o.Session!).ToHashSet();
            var open = upcoming.Where(s => !taken.Contains(s)).ToList();
            Shuffle(open);
            foreach (var session in open.Take(3))
            {
                session.Canceled = true;
            }
            // About one in ten open ones are only in the CSV, so importing it shows new appointments.
            foreach (var session in open.Skip(3).Where(_ => rng.Next(10) == 0))
            {
                session.InDatabase = false;
            }
        }

        private DemoObservationRow ClaimUpcoming(DemoSessionRow session)
        {
            var observation = new DemoObservationRow
            {
                Semester = current, Tutor = session.Tutor, Observer = FreeObserver(CurrentObservers, session.StartsAt),
                StartsAt = session.StartsAt, Location = session.Location, Course = session.Course,
                Session = session, Status = ObservationStatus.Scheduled,
                ClaimedAt = Max(NavigateFrom, today.AddDays(-(1 + rng.Next(8)))).AddHours(9 + rng.Next(8)).AddMinutes(rng.Next(60)),
            };
            site.Observations.Add(observation);
            return observation;
        }

        // The observation was an imported appointment that its observer claimed.
        private void Claimed(DemoObservationRow observation, DateTime claimedAt)
        {
            var minutes = observation.StartsAt.Hour == 17 && observation.StartsAt.Minute == 30 ? 30 : rng.Next(2) == 0 ? 30 : 60;
            var session = new DemoSessionRow
            {
                Tutor = observation.Tutor, StartsAt = observation.StartsAt, EndsAt = observation.StartsAt.AddMinutes(minutes),
                Course = observation.Course, Location = observation.Location,
            };
            site.Sessions.Add(session);
            observation.Session = session;
            observation.DropIn = false;
            observation.ClaimedAt = claimedAt.Date.AddHours(9 + rng.Next(8)).AddMinutes(rng.Next(60));
        }

        private DemoSessionRow AddSession(DemoTutorRow tutor, DateTime day)
        {
            // 9:00 AM to 5:30 PM on the half hour; 30 or 60 minutes, ending by 6 PM.
            var startsAt = day.AddHours(9).AddMinutes(30 * rng.Next(18));
            var minutes = startsAt.Hour == 17 && startsAt.Minute == 30 ? 30 : rng.Next(2) == 0 ? 30 : 60;
            var session = new DemoSessionRow
            {
                Tutor = tutor, StartsAt = startsAt, EndsAt = startsAt.AddMinutes(minutes),
                Course = Courses[rng.Next(Courses.Length)], Location = DemoRoster.Locations[rng.Next(DemoRoster.Locations.Count)],
            };
            site.Sessions.Add(session);
            return session;
        }

        private DemoObservationRow AddObservation(DemoSemester semester, DemoTutorRow tutor, DateTime date,
            ObservationStatus status, List<DemoObserverRow> observers)
        {
            // 9:00 AM to 5:30 PM on the half hour.
            var startsAt = date.AddHours(9).AddMinutes(30 * rng.Next(18));
            var observation = new DemoObservationRow
            {
                Semester = semester, Tutor = tutor, Observer = FreeObserver(observers, startsAt), StartsAt = startsAt,
                Location = DemoRoster.Locations[rng.Next(DemoRoster.Locations.Count)], Course = Courses[rng.Next(Courses.Length)],
                Status = status, DropIn = rng.Next(100) < 15,
            };
            site.Observations.Add(observation);
            return observation;
        }

        private List<DateTime> Completed(DemoTutorRow tutor) => site.Observations
            .Where(o => o.Tutor == tutor && o.Semester == current && o.Status == ObservationStatus.Completed)
            .Select(o => o.StartsAt.Date).OrderBy(d => d).ToList();

        // ObservationRules: under two observations, and at least 14 days after the last one.
        private bool CanBeObservedOn(DemoTutorRow tutor, DateTime when)
        {
            var completed = Completed(tutor);
            return completed.Count < 2 && (completed.Count == 0 || completed[^1] <= when.Date.AddDays(-DaysBetween));
        }

        // Observation 1 and 2 in date order, per tutor and semester.
        private void Number()
        {
            foreach (var group in site.Observations.Where(o => o.Status == ObservationStatus.Completed).GroupBy(o => (o.Tutor, o.Semester)))
            {
                var number = 1;
                foreach (var observation in group.OrderBy(o => o.StartsAt))
                {
                    observation.Number = number++;
                }
            }
        }

        private void Forms()
        {
            foreach (var group in site.Observations.Where(o => o.Status == ObservationStatus.Completed).GroupBy(o => (o.Tutor, o.Semester)))
            {
                string? previousGoal = null;
                foreach (var observation in group.OrderBy(o => o.StartsAt))
                {
                    var semesterEnd = observation.Semester == current ? Yesterday : observation.Semester.End;
                    observation.Form = DemoFeedback.Submitted(rng, observation, skill[observation.Tutor] + (observation.Number == 2 ? 0.4 : 0),
                        previousGoal, latest: semesterEnd);
                    previousGoal = observation.Form.Goal;
                }
            }
        }

        // A few submitted forms were corrected later: a rating, the wording, a wrong location...
        private void Corrections()
        {
            var forms = site.Observations.Where(o => o.Form is { Submitted: true }).ToList();
            var recent = forms.Where(o => o.Semester == current && o.Form!.SavedAt.Date <= today.AddDays(-3)).ToList();
            var older = forms.Where(o => o.Semester == previous).ToList();
            Shuffle(recent);
            Shuffle(older);

            var index = 0;
            foreach (var observation in recent.Take(6).Concat(older.Take(2)))
            {
                var form = observation.Form!;
                // A day to four after it was submitted; a current one no later than yesterday.
                var at = form.SavedAt.Date.AddDays(1 + rng.Next(4)).AddHours(9 + rng.Next(8)).AddMinutes(rng.Next(60));
                at = at.DayOfWeek switch { DayOfWeek.Saturday => at.AddDays(2), DayOfWeek.Sunday => at.AddDays(1), _ => at };
                if (observation.Semester == current)
                {
                    at = Max(Min(at, Yesterday.AddHours(17)), form.SavedAt.AddMinutes(30));
                }
                form.Corrections.Add(new DemoCorrection(at, ByAdmin: index++ % 4 == 1, DemoFeedback.EarlierVersion(rng, form)));
            }
        }

        // Two to four weekly free blocks for each PA who can sign in.
        private void Availability()
        {
            foreach (var observer in CurrentObservers)
            {
                var weekdays = new List<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
                Shuffle(weekdays);
                foreach (var day in weekdays.Take(2 + rng.Next(3)).OrderBy(d => d))
                {
                    var from = new TimeOnly(9 + rng.Next(6), rng.Next(2) * 30);
                    observer.Availability.Add((day, from, from.AddHours(2 + rng.Next(3))));
                }
            }
        }

        // Someone not already observing at that time, if one can be found quickly.
        private DemoObserverRow FreeObserver(List<DemoObserverRow> observers, DateTime startsAt)
        {
            var observer = observers[rng.Next(observers.Count)];
            for (var tries = 0; tries < 30 && !observerBusy.Add((observer, startsAt)); tries++)
            {
                observer = observers[rng.Next(observers.Count)];
            }
            return observer;
        }

        private List<(DemoTutorRow, T)> Assign<T>(List<DemoTutorRow> tutors, (T Story, int Percent)[] mix)
        {
            var stories = new List<T>();
            foreach (var (story, percent) in mix[..^1])
            {
                stories.AddRange(Enumerable.Repeat(story, tutors.Count * percent / 100));
            }
            stories.AddRange(Enumerable.Repeat(mix[^1].Story, tutors.Count - stories.Count));
            Shuffle(stories);
            return tutors.Zip(stories).ToList();
        }

        private HashSet<DateTime> DaysOf(DemoTutorRow tutor) =>
            tutorDays.TryGetValue(tutor, out var days) ? days : tutorDays[tutor] = [];

        // A random weekday from..to (inclusive) the tutor has nothing on yet, or null if there is none.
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
        private string UniqueInitials(string first, string last)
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
            return candidates.First(initials.Add);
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
