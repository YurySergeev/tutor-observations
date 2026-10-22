namespace TutorObservations.Web.Data.Tracking;

// A read-only calendar entry backed by an existing observation attempt.
public sealed record ObservationCalendarEntry(
    int ObservationId,
    int TutorId,
    string TutorName,
    DateTime Date,
    ObservationStatus Status,
    int? ObservationNumber,
    string Observer,
    string Location,
    string Semester)
{
    public string StatusLabel => Status == ObservationStatus.NoShow ? "No-show" : Status.ToString();
    public string TimeLabel => Date.TimeOfDay == TimeSpan.Zero ? "Date only" : Date.ToString("h:mm tt");
}
