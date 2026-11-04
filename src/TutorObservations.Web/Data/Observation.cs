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

    // The imported appointment this observation covers. Null for history loaded from the old
    // workbook, which had no appointments. The scheduler always sets it.
    public int? TutoringSessionId { get; set; }
    public TutoringSession? TutoringSession { get; set; }

    // Which of the tutor's two observations this is (1 or 2). Set when the observation is completed
    // or when its form is started; null for canceled, no-show and not-yet-assigned attempts.
    public int? ObservationNumber { get; set; }

    // Appointment date and time.
    public DateTime? ScheduledDate { get; set; }

    public DateTime? CompletedDate { get; set; }

    public MeetingType? MeetingType { get; set; }
    public AppointmentType? AppointmentType { get; set; }
    public ObservationStatus Status { get; set; } = ObservationStatus.Scheduled;

    public string? Notes { get; set; }

    public ObservationForm? Form { get; set; }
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
