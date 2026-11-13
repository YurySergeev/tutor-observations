namespace TutorObservations.Web.Data.Tracking;

// Shared by the tracking grid and calendar so tutor progress uses the same palette.
public sealed record TutorProgressAppearance(string Tint, string Bar, string Label)
{
    public static TutorProgressAppearance? For(string? status, int completedCount) =>
        status == "PA" ? new("#faf3fa", "#b06ab3", "PA") :
        completedCount >= 2 ? new("#f4faf1", "#4caf50", "2 completed observations") :
        completedCount == 1 ? new("#fffbea", "#f5a623", "1 completed observation") : null;

    // The calendar and Find a Session also mark "no completed observation" with a red bar on white,
    // matching the "No Obs." legend. Separate from For, because the tracking grid relies on For
    // returning null for "no tint".
    public static TutorProgressAppearance NoObservations { get; } = new("#ffffff", "#dc3545", "No completed observations");

    public static TutorProgressAppearance? ForSchedule(string? status, int completedCount) =>
        For(status, completedCount) ?? (status == "PA" ? null : NoObservations);

    public string RowStyle => $"--tutor-tint:{Tint};--tutor-bar:{Bar};";
}
