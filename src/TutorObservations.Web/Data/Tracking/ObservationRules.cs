namespace TutorObservations.Web.Data.Tracking;

// The observation rules in one place (from Paige's Find An Observation page and the ASC requirements),
// so the tracking grid, the Find An Observation page and later the scheduler all agree.
//
//  * Every tutor needs 2 completed observations per semester. PAs are not observed.
//  * Status "New" = new tutor, null = returning tutor, "PA" = Program Assistant.
//  * Observation 2 is only due 2 weeks after Observation 1 (no re-observing within 2 weeks).
public static class ObservationRules
{
    public const int RequiredObservations = 2;
    public const int DaysBetweenObservations = 14;

    public const string StatusNew = "New";
    public const string StatusPa = "PA";

    // Filter names, in the order the drop-downs show them.
    public const string All = "All";
    public const string NewAll = "New Tutors - All";
    public const string ReturningAll = "Returning Tutors - All";
    public const string NewObservation1Needed = "New Tutors - Observation 1 Needed";
    public const string ReturningObservation1Needed = "Returning Tutors - Observation 1 Needed";
    public const string NewObservation2Needed = "New Tutors - Observation 2 Needed";
    public const string ReturningObservation2Needed = "Returning Tutors - Observation 2 Needed";
    public const string BothCompleted = "Both Observations Completed";
    public const string ProgramAssistants = "PAs";

    public static IReadOnlyList<string> Filters { get; } =
    [
        All, NewAll, ReturningAll,
        NewObservation1Needed, ReturningObservation1Needed,
        NewObservation2Needed, ReturningObservation2Needed,
        BothCompleted, ProgramAssistants,
    ];

    public static bool IsNew(TutorRow t) => t.Status == StatusNew;
    public static bool IsReturning(TutorRow t) => t.Status is null;
    public static bool IsProgramAssistant(TutorRow t) => t.Status == StatusPa;

    public static bool NeedsObservation1(TutorRow t) => !IsProgramAssistant(t) && t.Observ1 is null;

    // Observation 2 is due once Observation 1 is at least 2 weeks old.
    public static bool NeedsObservation2(TutorRow t, DateTime today) =>
        !IsProgramAssistant(t)
        && t.Observ1 is { } first
        && first.Date <= today.Date.AddDays(-DaysBetweenObservations)
        && t.Observ2 is null;

    public static bool BothObservationsCompleted(TutorRow t) => t.Observ1 is not null && t.Observ2 is not null;

    // Who may be put on the schedule today: not a PA, fewer than 2 observations,
    // and no completed observation in the last 2 weeks.
    public static bool CanBeScheduled(TutorRow t, DateTime today)
    {
        if (IsProgramAssistant(t) || t.ObsCount >= RequiredObservations)
        {
            return false;
        }
        var latest = new[] { t.Observ1, t.Observ2 }.Max();
        return latest is null || latest.Value.Date <= today.Date.AddDays(-DaysBetweenObservations);
    }

    // Whether this tutor may be observed on a given date. CanBeScheduled asks about today, which is
    // right for the tracking grid; this measures the 14-day gap against the date of the session being
    // claimed, so a future slot that clears the gap is bookable even when today does not.
    public static bool CanBeObservedOn(TutorRow t, DateTime sessionDate)
    {
        if (IsProgramAssistant(t) || t.ObsCount >= RequiredObservations)
        {
            return false;
        }
        var latest = new[] { t.Observ1, t.Observ2 }.Max();
        return latest is null || latest.Value.Date <= sessionDate.Date.AddDays(-DaysBetweenObservations);
    }

    public static IEnumerable<TutorRow> Apply(string? filter, IEnumerable<TutorRow> tutors, DateTime today) => filter switch
    {
        NewAll => tutors.Where(IsNew),
        ReturningAll => tutors.Where(IsReturning),
        NewObservation1Needed => tutors.Where(t => IsNew(t) && NeedsObservation1(t)),
        ReturningObservation1Needed => tutors.Where(t => IsReturning(t) && NeedsObservation1(t)),
        NewObservation2Needed => tutors.Where(t => IsNew(t) && NeedsObservation2(t, today)),
        ReturningObservation2Needed => tutors.Where(t => IsReturning(t) && NeedsObservation2(t, today)),
        BothCompleted => tutors.Where(BothObservationsCompleted),
        ProgramAssistants => tutors.Where(IsProgramAssistant),
        _ => tutors,
    };

    // Tutor search, on Statistics and in the top bar: tutors whose last name, first name or Kent
    // username contains the text, or whose name does as "Last, First" or "First Last". Blank text keeps everyone.
    public static IEnumerable<TutorRow> Search(string? text, IEnumerable<TutorRow> tutors)
    {
        var wanted = text?.Trim();
        if (string.IsNullOrEmpty(wanted))
        {
            return tutors;
        }
        return tutors.Where(t =>
            t.LastName.Contains(wanted, StringComparison.OrdinalIgnoreCase)
            || t.FirstName.Contains(wanted, StringComparison.OrdinalIgnoreCase)
            || t.User.Contains(wanted, StringComparison.OrdinalIgnoreCase)
            || t.TutorName.Contains(wanted, StringComparison.OrdinalIgnoreCase)
            || $"{t.FirstName} {t.LastName}".Contains(wanted, StringComparison.OrdinalIgnoreCase));
    }

    // Tutors with exactly none, one, or both of the required observations, as the Statistics page
    // counts them: PAs are never included. Null keeps everyone, PAs too.
    public static IEnumerable<TutorRow> WithCompleted(int? observations, IEnumerable<TutorRow> tutors) => observations switch
    {
        null => tutors,
        >= RequiredObservations => tutors.Where(t => !IsProgramAssistant(t) && t.ObsCount >= RequiredObservations),
        _ => tutors.Where(t => !IsProgramAssistant(t) && t.ObsCount == observations),
    };
}
