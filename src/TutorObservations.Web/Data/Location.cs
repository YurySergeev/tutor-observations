using System.ComponentModel.DataAnnotations;

namespace TutorObservations.Web.Data;

public class Location
{
    public int LocationId { get; set; }

    // e.g. "CUE 112", "Library 2nd Floor". Unique.
    [MaxLength(100)]
    public string Name { get; set; } = "";
}
