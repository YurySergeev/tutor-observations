namespace TutorObservations.Web.Data;

public class Observation
{
    public int ObservationId { get; set; }
    public int TutorId { get; set; }
    public Tutor Tutor { get; set; } = null!;
    public int? LocationId { get; set; }
    public Location? Location { get; set; }
    public int? SemesterId { get; set; }
    public Semester? Semester { get; set; }
    public int ObservationNumber { get; set; }
    public DateTime? ScheduledDate { get; set; }
    public DateTime? CompletedDate { get; set; }
    public string? Notes { get; set; }
}