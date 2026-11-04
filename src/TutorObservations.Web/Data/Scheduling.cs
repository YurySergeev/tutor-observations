using System.ComponentModel.DataAnnotations;

namespace TutorObservations.Web.Data;

// One tutoring session from the Navigate CSV. No student fields on purpose.
public class TutoringSession
{
    public int Id { get; set; }

    [MaxLength(200)]
    public string ExternalKey { get; set; } = "";   // Navigate appointment id, or "tutorUser|startsAt" if the CSV has none

    public int TutorId { get; set; }                // roster row Id, matched by Kent username
    public DateTime StartsAt { get; set; }
    public DateTime EndsAt { get; set; }
    public string? Course { get; set; }
    public string? Location { get; set; }

    [MaxLength(20)]
    public string Status { get; set; } = SessionStatus.Scheduled;

    public DateTime LastImportedAt { get; set; } = DateTime.UtcNow;
}

// Weekly free block for an observer (PA, GA or Dept Head).
// Keyed by ProgramAssistantId so observers are identified the same way everywhere.
public class ObserverAvailability
{
    public int Id { get; set; }
    public int ProgramAssistantId { get; set; }
    public ProgramAssistant ProgramAssistant { get; set; } = null!;
    public DayOfWeek Day { get; set; }
    public TimeOnly StartTime { get; set; }
    public TimeOnly EndTime { get; set; }
}

// Claiming a session creates an Observation with Status = Scheduled and TutoringSessionId set.
// There is no separate claim table: see docs/plans/observation-scheduling-plan.md.
public static class SessionStatus
{
    public const string Scheduled = "Scheduled";
    public const string Canceled = "Canceled";
}