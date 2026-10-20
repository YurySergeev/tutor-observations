using System.ComponentModel.DataAnnotations.Schema;

namespace TutorObservations.Web.Data;

public class TutorObservation
{
    public int Id { get; set; }                  // database key
    public int Number { get; set; }              // the "#" column
    public string LastName { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string User { get; set; } = "";
    public string? Status { get; set; }          // "New", "PA", or null
    public DateTime? Observ1 { get; set; }
    public DateTime? Observ2 { get; set; }
    public string StaffNotes { get; set; } = "";

    // "Last, First" for display (the form page uses it). Not stored in the database.
    [NotMapped]
    public string TutorName =>
        string.IsNullOrWhiteSpace(FirstName) ? LastName : $"{LastName}, {FirstName}";

    public int ObsCount => (Observ1 != null ? 1 : 0) + (Observ2 != null ? 1 : 0);
    public bool IsComplete => ObsCount == 2;
}