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

// Weekly free block for a PA or GA.
public class ObserverAvailability
{
    public int Id { get; set; }
    public string ObserverId { get; set; } = "";    // Identity user id
    public DayOfWeek Day { get; set; }
    public TimeOnly StartTime { get; set; }
    public TimeOnly EndTime { get; set; }
}

// An observer claims a session to observe. Hidden from tutors.
public class ObservationClaim
{
    public int Id { get; set; }
    public int TutoringSessionId { get; set; }
    public int TutorId { get; set; }
    public string ObserverId { get; set; } = "";
    public string ObserverName { get; set; } = "";
    public int ObservationNumber { get; set; }      // 1 or 2

    [MaxLength(20)]
    public string Status { get; set; } = ClaimStatus.Scheduled;
    public string? CancelReason { get; set; }

    public int? ObservationFormId { get; set; }     // set when the form is started
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public static class SessionStatus
{
    public const string Scheduled = "Scheduled";
    public const string Cancelled = "Cancelled";
}

public static class ClaimStatus
{
    public const string Scheduled = "Scheduled";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";
    public const string NoShow    = "NoShow";
}