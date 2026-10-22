using System.ComponentModel.DataAnnotations;

namespace TutorObservations.Web.Data;

// A Program Assistant who conducts observations. The workbook identifies PAs by initials.
// ApplicationUserId links the PA to their login account once one exists.
public class ProgramAssistant
{
    public int ProgramAssistantId { get; set; }

    [MaxLength(100)]
    public string FirstName { get; set; } = "";

    [MaxLength(100)]
    public string LastName { get; set; } = "";

    [MaxLength(10)]
    public string Initials { get; set; } = "";

    public string? ApplicationUserId { get; set; }
    public ApplicationUser? ApplicationUser { get; set; }

    public List<Observation> Observations { get; set; } = [];
}
