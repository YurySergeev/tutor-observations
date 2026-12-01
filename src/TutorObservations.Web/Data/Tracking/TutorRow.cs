namespace TutorObservations.Web.Data.Tracking;

// A saved tutor who is not on the current semester's roster. LastOnRoster is the newest semester
// whose roster they were on, or null if they have never been on one.
public sealed record OffRosterTutor(int Id, string TutorName, string User, string? Status, string? LastOnRoster);

// One tutor as the tracking grid shows it: roster fields plus the dates of Observation 1 and 2
// for the current semester. Observ1 / Observ2 are the completed dates of the tutor's observations
// numbered 1 and 2; editing them in the grid updates those observations.
public sealed class TutorRow
{
    public int Id { get; set; }                  // TutorId
    public int Number { get; set; }              // the "#" column (position in name order)
    public string LastName { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string User { get; set; } = "";
    public string? Status { get; set; }          // "New", "PA" or null (returning)
    public DateTime? Observ1 { get; set; }
    public DateTime? Observ2 { get; set; }
    public string StaffNotes { get; set; } = "";
    public int CompletedCount { get; set; }      // every completed observation this semester (1, 2, 3, ...)
    public Guid Version { get; set; }            // Tutor.Version when the row was loaded, to catch edit clashes

    public string TutorName => string.IsNullOrWhiteSpace(FirstName) ? LastName : $"{LastName}, {FirstName}";
    public int ObsCount => (Observ1 != null ? 1 : 0) + (Observ2 != null ? 1 : 0);
    public bool IsComplete => ObsCount == ObservationRules.RequiredObservations;
}
