namespace TutorObservations.Web.Data.Tracking;

// One tab on the observation form: a numbered observation ("Observation 3") or an unsubmitted draft.
public sealed record FormTab(int ObservationId, string Label);

// The tutor's tabs this semester, plus the open booking the "Next observation" tab attaches to
// (the oldest scheduled observation with no number and no form yet), if there is one.
public sealed record FormTabs(IReadOnlyList<FormTab> Tabs, int? NextOpenObservationId);

// A form ready to edit. ObservationId is null for a new observation that is created on first save.
public sealed record LoadedForm( int? ObservationId, ObservationForm Form, MeetingType? MeetingType = null, PreviousGoal? PreviousGoal = null);
// What a save produced: the observation it is on, and its number once it is completed.
public sealed record SavedForm(int ObservationId, int? ObservationNumber);

public sealed record PreviousGoal(string? Goal, string? ActionStep1, string? ActionStep2);

