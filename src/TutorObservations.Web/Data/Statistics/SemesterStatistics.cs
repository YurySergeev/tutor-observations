using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Web.Data.Statistics;

// What the Statistics page needs to know about one observation. Released and appointment-cancelled
// are told apart the same way as on the calendar: by the appointment behind the observation.
public sealed record ObservationFact(
    ObservationStatus Status,
    DateTime? ScheduledDate,
    DateTime? CompletedDate,
    string? Observer,
    bool HasAppointment,
    bool AppointmentCancelled);

// Tutors by how many of the two required observations they have.
public sealed record ProgressCounts(int None, int One, int Both)
{
    public int Total => None + One + Both;
}

public sealed record StatusCounts(
    int Completed,
    int ScheduledUpcoming,
    int ScheduledOverdue,
    int NoShow,
    int Released,
    int AppointmentCancelled,
    int Canceled);

// ReadyForObservation2 covers new and returning tutors; the lookup filters them separately.
public sealed record AttentionCounts(
    int ReadyForObservation2, int WaitingOnGap, int ScheduledOverdue, int UpForGrabs, int ReadyForObservation2New = 0)
{
    public int ReadyForObservation2Returning => ReadyForObservation2 - ReadyForObservation2New;
}

// Where today falls in the semester. Week 0 means it has not started.
public sealed record SemesterTime(int Week, int TotalWeeks, int WeeksLeft, int DaysLeft, bool Started, bool Ended);

public sealed record WeekCount(int Week, DateTime StartsOn, int Completed);

public sealed record ObserverCounts(string Observer, int Completed, int Scheduled, int NoShow, int Released);

public sealed record SemesterStatisticsResult(
    string SemesterName,
    DateTime StartDate,
    DateTime EndDate,
    SemesterTime Time,
    ProgressCounts NewTutors,
    ProgressCounts ReturningTutors,
    int ProgramAssistants,
    int ObservationsCounted,
    int ObservationsRequired,
    StatusCounts Statuses,
    AttentionCounts Attention,
    IReadOnlyList<WeekCount> CompletedPerWeek,
    double AveragePerWeekSoFar,
    double? NeededPerWeek,
    IReadOnlyList<ObserverCounts> Observers)
{
    // Tutors who are observed: everyone but the PAs.
    public ProgressCounts Tutors => new(
        NewTutors.None + ReturningTutors.None,
        NewTutors.One + ReturningTutors.One,
        NewTutors.Both + ReturningTutors.Both);

    public int RequirementMet => Tutors.Both;
    public int RequirementMetPercent => SemesterStatistics.Percent(Tutors.Both, Tutors.Total);
    public int ObservationsPercent => SemesterStatistics.Percent(ObservationsCounted, ObservationsRequired);
    public int ObservationsStillNeeded => ObservationsRequired - ObservationsCounted;
}

// Every number on the Statistics page, worked out from the roster rows and the observations of the
// semester. Pure: no database and no clock, so each rule can be tested directly. Who is new,
// returning or a PA, and when Observation 2 is due, are decided by ObservationRules.
public static class SemesterStatistics
{
    public const string Unassigned = "Unassigned";

    public static SemesterStatisticsResult Build(
        IReadOnlyCollection<TutorRow> tutors,
        IReadOnlyCollection<ObservationFact> observations,
        Semester semester,
        DateTime now,
        int upForGrabs,
        bool includeObservers)
    {
        var observed = tutors.Where(t => !ObservationRules.IsProgramAssistant(t)).ToList();
        var newTutors = Progress(observed.Where(ObservationRules.IsNew));
        var returning = Progress(observed.Where(t => !ObservationRules.IsNew(t)));

        var statuses = Statuses(observations, now);
        var time = Time(semester, now.Date);
        var perWeek = CompletedPerWeek(observations, semester, time.TotalWeeks);
        // A completed semester's readiness figures stop at its end date rather than aging forever.
        var attentionDate = now.Date > semester.EndDate.Date ? semester.EndDate.Date : now.Date;

        // Only the two required observations count towards the total, so a third one for the same
        // tutor never pushes the semester past 100%.
        var counted = observed.Sum(t => Math.Min(t.ObsCount, ObservationRules.RequiredObservations));
        var required = observed.Count * ObservationRules.RequiredObservations;

        var elapsedWeeks = Math.Min(time.Week, time.TotalWeeks);
        var doneSoFar = perWeek.Where(w => w.Week <= elapsedWeeks).Sum(w => w.Completed);

        return new SemesterStatisticsResult(
            semester.Name, semester.StartDate.Date, semester.EndDate.Date, time,
            newTutors, returning,
            ProgramAssistants: tutors.Count(ObservationRules.IsProgramAssistant),
            ObservationsCounted: counted,
            ObservationsRequired: required,
            statuses,
            new AttentionCounts(
                ReadyForObservation2: observed.Count(t => ObservationRules.NeedsObservation2(t, attentionDate)),
                WaitingOnGap: observed.Count(t => t.ObsCount == 1 && !ObservationRules.NeedsObservation2(t, attentionDate)),
                ScheduledOverdue: statuses.ScheduledOverdue,
                UpForGrabs: upForGrabs,
                ReadyForObservation2New: observed.Count(t =>
                    ObservationRules.IsNew(t) && ObservationRules.NeedsObservation2(t, attentionDate))),
            perWeek,
            AveragePerWeekSoFar: elapsedWeeks > 0 ? Math.Round((double)doneSoFar / elapsedWeeks, 1) : 0,
            NeededPerWeek: time.WeeksLeft > 0 ? Math.Round((double)(required - counted) / time.WeeksLeft, 1) : null,
            includeObservers ? Observers(observations) : []);
    }

    // Whole percent, and 0 rather than a division by zero when there is nothing to count.
    public static int Percent(int part, int whole) =>
        whole <= 0 ? 0 : (int)Math.Round(100.0 * part / whole, MidpointRounding.AwayFromZero);

    public static ProgressCounts Progress(IEnumerable<TutorRow> tutors)
    {
        int none = 0, one = 0, both = 0;
        foreach (var t in tutors)
        {
            if (t.ObsCount >= ObservationRules.RequiredObservations) both++;
            else if (t.ObsCount == 1) one++;
            else none++;
        }
        return new ProgressCounts(none, one, both);
    }

    public static StatusCounts Statuses(IEnumerable<ObservationFact> observations, DateTime now)
    {
        int completed = 0, upcoming = 0, overdue = 0, noShow = 0, released = 0, appointmentCancelled = 0, canceled = 0;
        foreach (var o in observations)
        {
            switch (o.Status)
            {
                case ObservationStatus.Completed: completed++; break;
                case ObservationStatus.NoShow: noShow++; break;
                // Still open after its time has passed: somebody needs to record what happened.
                case ObservationStatus.Scheduled when o.ScheduledDate is { } due && due < now: overdue++; break;
                case ObservationStatus.Scheduled: upcoming++; break;
                case ObservationStatus.Canceled when o.AppointmentCancelled: appointmentCancelled++; break;
                case ObservationStatus.Canceled when o.HasAppointment: released++; break;
                // Workbook history: no appointment behind it, so the kind is unknown.
                case ObservationStatus.Canceled: canceled++; break;
            }
        }
        return new StatusCounts(completed, upcoming, overdue, noShow, released, appointmentCancelled, canceled);
    }

    // Weeks are counted in sevens from the first day of the semester, whatever weekday that is.
    public static SemesterTime Time(Semester semester, DateTime today)
    {
        var start = semester.StartDate.Date;
        var end = semester.EndDate.Date;
        today = today.Date;
        var totalWeeks = Math.Max(0, (end - start).Days) / 7 + 1;

        if (today < start)
        {
            return new SemesterTime(0, totalWeeks, totalWeeks, (end - today).Days, Started: false, Ended: false);
        }
        if (today > end)
        {
            return new SemesterTime(totalWeeks, totalWeeks, 0, 0, Started: true, Ended: true);
        }

        var week = (today - start).Days / 7 + 1;
        return new SemesterTime(week, totalWeeks, totalWeeks - week + 1, (end - today).Days, Started: true, Ended: false);
    }

    // One entry per week of the semester, including the weeks with none. A completion dated just
    // outside the semester dates is counted in the first or last week instead of being dropped.
    public static IReadOnlyList<WeekCount> CompletedPerWeek(
        IEnumerable<ObservationFact> observations, Semester semester, int totalWeeks)
    {
        var start = semester.StartDate.Date;
        var counts = new int[totalWeeks];
        foreach (var o in observations)
        {
            if (o.Status != ObservationStatus.Completed || (o.CompletedDate ?? o.ScheduledDate) is not { } date)
            {
                continue;
            }
            var index = (int)Math.Floor((date.Date - start).Days / 7.0);
            counts[Math.Clamp(index, 0, totalWeeks - 1)]++;
        }
        return counts.Select((count, i) => new WeekCount(i + 1, start.AddDays(7 * i), count)).ToList();
    }

    // How an observer is named on the page: first initial and last name ("P. Observer"). A PA
    // imported from the workbook may have initials only, and then those are all there is to show.
    public static string? ObserverName(string? firstName, string? lastName, string? initials)
    {
        firstName = firstName?.Trim();
        lastName = lastName?.Trim();
        if (string.IsNullOrEmpty(lastName))
        {
            return string.IsNullOrWhiteSpace(initials) ? null : initials.Trim();
        }
        return string.IsNullOrEmpty(firstName) ? lastName : $"{char.ToUpperInvariant(firstName[0])}. {lastName}";
    }

    // "P. Observer" sorts under O, like a list of people.
    private static string SortKey(string observer) =>
        observer.Length > 3 && observer[1] == '.' && observer[2] == ' ' ? $"{observer[3..]} {observer[0]}" : observer;

    public static IReadOnlyList<ObserverCounts> Observers(IEnumerable<ObservationFact> observations) =>
        observations
            .GroupBy(o => string.IsNullOrWhiteSpace(o.Observer) ? Unassigned : o.Observer.Trim())
            .Select(g => new ObserverCounts(
                g.Key,
                Completed: g.Count(o => o.Status == ObservationStatus.Completed),
                Scheduled: g.Count(o => o.Status == ObservationStatus.Scheduled),
                NoShow: g.Count(o => o.Status == ObservationStatus.NoShow),
                Released: g.Count(o => o.Status == ObservationStatus.Canceled && o.HasAppointment && !o.AppointmentCancelled)))
            .OrderBy(o => o.Observer == Unassigned)
            .ThenBy(o => SortKey(o.Observer), StringComparer.OrdinalIgnoreCase)
            .ToList();
}
