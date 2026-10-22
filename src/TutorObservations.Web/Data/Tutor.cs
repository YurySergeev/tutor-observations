using System.ComponentModel.DataAnnotations;

namespace TutorObservations.Web.Data;

public class Tutor
{
    public int TutorId { get; set; }

    // "Last, First" exactly as on the Tracking tab.
    [MaxLength(200)]
    public string TutorName { get; set; } = "";

    // Kent username (the USER column). Unique, so imports and lookups can match on it.
    [MaxLength(50)]
    public string User { get; set; } = "";

    // "New", "PA" or null (returning tutor), as on the Tracking tab.
    [MaxLength(20)]
    public string? Status { get; set; }

    // Staff Notes column on the Tracking tab.
    public string? Notes { get; set; }

    public List<Observation> Observations { get; set; } = [];
}
