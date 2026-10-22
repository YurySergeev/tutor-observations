using System.ComponentModel.DataAnnotations;

namespace TutorObservations.Web.Data;

public class Semester
{
    public int SemesterId { get; set; }

    // e.g. "Fall 2026". Unique.
    [MaxLength(50)]
    public string Name { get; set; } = "";

    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
}
