namespace TutorObservations.Web.Data;

public class ObservationForm
{
    public int ObservationFormId { get; set; }
    public int ObservationId { get; set; }
    public Observation Observation { get; set; } = null!;
    public string? Strengths { get; set; }
    public string? AreasForImprovement { get; set; }
    public string? Comments { get; set; }
}