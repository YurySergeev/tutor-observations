using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace TutorObservations.Web.Data;

// One row of the tracking roster (the Tracking tab of the old workbook).
public class Tutor
{
    public int TutorId { get; set; }

    [MaxLength(100)]
    public string LastName { get; set; } = "";

    [MaxLength(100)]
    public string FirstName { get; set; } = "";

    // Kent username (the USER column). Unique.
    [MaxLength(50)]
    public string User { get; set; } = "";

    // "New", "PA" or null (returning tutor).
    [MaxLength(20)]
    public string? Status { get; set; }

    // Staff Notes column.
    public string? Notes { get; set; }

    public List<Observation> Observations { get; set; } = [];

    // "Last, First" for display and for matching workbook rows. Not stored.
    [NotMapped]
    public string TutorName => string.IsNullOrWhiteSpace(FirstName) ? LastName : $"{LastName}, {FirstName}";
}
