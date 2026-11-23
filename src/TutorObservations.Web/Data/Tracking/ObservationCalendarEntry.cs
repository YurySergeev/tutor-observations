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
    public string? TutorStatus { get; init; }
    public int CompletedObservationCount { get; init; }
    public TutorProgressAppearance? NameAppearance => TutorProgressAppearance.For(TutorStatus, CompletedObservationCount);

    // What the calendar needs to label a cancellation and to offer "Cancel observation".
    public int? ProgramAssistantId { get; init; }
    public string? Notes { get; init; }
    // False for workbook history, which has no imported appointment behind it.
    public bool HasAppointment { get; init; }
    public bool HasCalendarDownload { get; init; }
    public int? ReassignableSessionId { get; init; }
    // Cancelled because the appointment itself was (student or tutor), so nobody can claim it.
    public bool AppointmentCancelled { get; init; }
    // Cancelled by the observer, and the appointment is still free (SchedulingRules.IsUpForGrabs).
    public bool UpForGrabs { get; init; }

    // A released entry stops being "up for grabs" once someone else claims it or its time passes.
    public string StatusLabel => Status switch
    {
        ObservationStatus.NoShow => "No-show",
        ObservationStatus.Canceled when AppointmentCancelled => "Appointment cancelled",
        ObservationStatus.Canceled when UpForGrabs => "Released · up for grabs",
        ObservationStatus.Canceled when HasAppointment => "Released",
        _ => Status.ToString(),
    };
    public string TimeLabel => Date.TimeOfDay == TimeSpan.Zero ? "" : Date.ToString("h:mm tt");
}
