using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Web.Data.Scheduling;

// Who most needs an observation, for ordering Find a Session. Pure, like ObservationRules:
//
//   1  new tutor, no observations          3  returning tutor, no observations
//   2  new tutor, one observation          4  returning tutor, one observation
//   5  everyone else (both done, or a PA), who can never be claimed anyway
//
// "One observation" means exactly one completed this semester. The 14-day gap is not part of the
// tier: SchedulingRules measures it against the appointment's date and gives it as the reason.
public static class SessionPriority
{
    public const int NewNoObservations = 1;
    public const int NewOneObservation = 2;
    public const int ReturningNoObservations = 3;
    public const int ReturningOneObservation = 4;
    public const int Last = 5;

    // The tutor filters Find a Session offers. Same text as the tracking grid's, minus
    // "Both Completed" and "PAs", which are never claimable.
    public static IReadOnlyList<string> Filters { get; } =
    [
        ObservationRules.All, ObservationRules.NewAll, ObservationRules.ReturningAll,
        ObservationRules.NewObservation1Needed, ObservationRules.ReturningObservation1Needed,
        ObservationRules.NewObservation2Needed, ObservationRules.ReturningObservation2Needed,
    ];

    public static int For(TutorRow tutor)
    {
        if (ObservationRules.IsProgramAssistant(tutor) || tutor.ObsCount >= ObservationRules.RequiredObservations)
        {
            return Last;
        }

        return (ObservationRules.IsNew(tutor), ObservationRules.IsReturning(tutor), tutor.ObsCount) switch
        {
            (true, _, 0) => NewNoObservations,
            (true, _, 1) => NewOneObservation,
            (_, true, 0) => ReturningNoObservations,
            (_, true, 1) => ReturningOneObservation,
            _ => Last,
        };
    }

    public static string Label(int tier) => tier switch
    {
        NewNoObservations => "New · needs Observation 1",
        NewOneObservation => "New · needs Observation 2",
        ReturningNoObservations => "Returning · needs Observation 1",
        ReturningOneObservation => "Returning · needs Observation 2",
        _ => "Both observations done, or a PA",
    };

    // Whether a board row passes one of the Filters. Built on the tier, so the filter and the
    // priority order can never disagree. Unknown or empty filter = All.
    public static bool Matches(string? filter, SessionRow row) => filter switch
    {
        ObservationRules.NewAll => row.TutorStatus == ObservationRules.StatusNew,
        ObservationRules.ReturningAll => row.TutorStatus is null,
        ObservationRules.NewObservation1Needed => row.Priority == NewNoObservations,
        ObservationRules.NewObservation2Needed => row.Priority == NewOneObservation,
        ObservationRules.ReturningObservation1Needed => row.Priority == ReturningNoObservations,
        ObservationRules.ReturningObservation2Needed => row.Priority == ReturningOneObservation,
        _ => true,
    };
}
