namespace TutorObservations.Web.Data.Tracking;

public enum ObserveNowStatus
{
    NeedsFirst,       // nothing completed this semester
    NextDue,          // fewer than the required two, and the 14-day gap is over
    InsideGap,        // last observed under 14 days ago
    RequirementMet,   // two or more done; another one is allowed
}

// One tutor on the Observe now picker. BookedBy / BookedAt: the soonest open booking from today on.
public sealed record ObserveNowRow(
    int TutorId, string TutorName, string User, ObserveNowStatus Status, int Completed,
    DateTime? LastCompleted, DateTime? GapEnds, string? BookedBy, DateTime? BookedAt)
{
    public string Label => Status switch
    {
        ObserveNowStatus.NeedsFirst => "Needs Observation 1",
        ObserveNowStatus.NextDue => $"Observation {Completed + 1} due",
        ObserveNowStatus.InsideGap => $"Observed {LastCompleted:M/d}; gap ends {GapEnds:M/d}",
        _ => $"{Completed} done (requirement met)",
    };

    // Shown once before the form opens; null means open straight away. Warn, never block.
    public string? Warning => Status switch
    {
        ObserveNowStatus.InsideGap => $"Last observed {LastCompleted:M/d}; the 14-day gap ends {GapEnds:M/d}. Observe anyway?",
        ObserveNowStatus.RequirementMet => $"Already has both required observations; this will be Observation {Completed + 1}. Observe anyway?",
        _ => null,
    };
}

public static class ObserveNowRules
{
    // Same 14-day boundary as ObservationRules.NeedsObservation2: exactly 14 days is due.
    public static (ObserveNowStatus Status, DateTime? GapEnds) StatusFor(int completed, DateTime? lastCompleted, DateTime today)
    {
        if (lastCompleted is { } last && last.Date > today.Date.AddDays(-ObservationRules.DaysBetweenObservations))
        {
            return (ObserveNowStatus.InsideGap, last.Date.AddDays(ObservationRules.DaysBetweenObservations));
        }
        return completed switch
        {
            0 => (ObserveNowStatus.NeedsFirst, null),
            < ObservationRules.RequiredObservations => (ObserveNowStatus.NextDue, null),
            _ => (ObserveNowStatus.RequirementMet, null),
        };
    }
}
