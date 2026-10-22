using System.ComponentModel.DataAnnotations;

namespace TutorObservations.Web.Data;

// One scheduled observation attempt (one row on a monthly scheduling tab).
// Only attempts with Status = Completed count toward a tutor's two observations.
public class Observation
{
    public int ObservationId { get; set; }

    public int TutorId { get; set; }
    public Tutor Tutor { get; set; } = null!;

    // The PA who observes ("Observing PA" initials on the scheduling tab).
    public int? ProgramAssistantId { get; set; }
    public ProgramAssistant? ProgramAssistant { get; set; }

    public int? LocationId { get; set; }
    public Location? Location { get; set; }

    public int? SemesterId { get; set; }
    public Semester? Semester { get; set; }

    // 1 or 2 once the observation is completed; null while scheduled, canceled or a no-show.
    public int? ObservationNumber { get; set; }

    // Appointment date and time.
    public DateTime? ScheduledDate { get; set; }

    public DateTime? CompletedDate { get; set; }

    public MeetingType? MeetingType { get; set; }
    public AppointmentType? AppointmentType { get; set; }
    public ObservationStatus Status { get; set; } = ObservationStatus.Scheduled;

    public string? Notes { get; set; }
}

public enum ObservationStatus
{
    Scheduled,
    Completed,
    Canceled,
    NoShow,
}

public enum MeetingType
{
    InPerson,
    Virtual,
}

public enum AppointmentType
{
    Scheduled,
    DropIn,
}
