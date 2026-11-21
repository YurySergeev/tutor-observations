using Microsoft.EntityFrameworkCore;
using TutorObservations.Web.Data.Audit;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Web.Data.Reports;

// Turns the semester's data into rows of strings, ready for CsvWriter.
//
// Deliberately carries no written feedback from the observation form: DidWell, CouldImprove, Goal,
// ActionStep and Summary are a tutor's performance criticism, and a spreadsheet of that on someone's
// laptop is outside every control the app has. See docs/plans/csv-export-plan.md.
// Each report built here is a download (see ReportEndpoints), so it is recorded in the audit log:
// student data leaving the app, who took it and when.
public class ReportService(IDbContextFactory<ApplicationDbContext> factory, TrackingService tracking, SemesterService semesters, AuditLog audit)
{
    private const string DateFormat = "M/d/yyyy";

    public Task<List<string[]>> TutorProgressAsync(CancellationToken ct = default) =>
        TutorProgressAsync(semesterId: null, ct);

    public async Task<List<string[]>> TutorProgressAsync(int? semesterId, CancellationToken ct = default)
    {
        var semester = await GetSemesterAsync(semesterId, ct)
            ?? throw new InvalidOperationException("That semester could not be found.");
        List<string[]> rows =
        [
            ["#", "Last Name", "First Name", "Kent Username", "Status",
             "Observation 1", "Observation 2", "Completed", "Staff Notes"],
        ];

        foreach (var t in await tracking.GetRowsForSemesterAsync(semester.SemesterId, ct))
        {
            rows.Add([
                t.Number.ToString(),
                t.LastName,
                t.FirstName,
                t.User,
                t.Status switch
                {
                    ObservationRules.StatusNew => "New",
                    ObservationRules.StatusPa => "Program Assistant",
                    _ => "Returning",
                },
                t.Observ1?.ToString(DateFormat) ?? "",
                t.Observ2?.ToString(DateFormat) ?? "",
                t.CompletedCount.ToString(),
                t.StaffNotes,
            ]);
        }

        await RecordDownloadAsync("tutor progress", semester, rows.Count - 1, ct);
        return rows;
    }

    public Task<List<string[]>> ObservationDetailAsync(CancellationToken ct = default) =>
        ObservationDetailAsync(semesterId: null, ct);

    public async Task<List<string[]>> ObservationDetailAsync(int? semesterId, CancellationToken ct = default)
    {
        var semester = await GetSemesterAsync(semesterId, ct)
            ?? throw new InvalidOperationException("That semester could not be found.");
        await using var db = await factory.CreateDbContextAsync(ct);

        var observations = await db.Observations.AsNoTracking()
            .Where(o => o.SemesterId == semester.SemesterId)
            .Include(o => o.Tutor)
            .Include(o => o.ProgramAssistant)
            .Include(o => o.Location)
            .Include(o => o.Form)
            .OrderBy(o => o.ScheduledDate).ThenBy(o => o.Tutor.LastName)
            .ToListAsync(ct);

        List<string[]> rows =
        [
            ["Tutor Last Name", "Tutor First Name", "Kent Username", "Observation Number", "Status",
             "Scheduled Date", "Scheduled Time", "Completed Date", "Observer", "Observer Initials",
             "Location", "Post-Observation Meeting", "Form Status", "Appointment Type", "Meeting Type", "Notes"],
        ];

        foreach (var o in observations)
        {
            var observer = o.ProgramAssistant;

            rows.Add([
                o.Tutor.LastName,
                o.Tutor.FirstName,
                o.Tutor.User,
                o.ObservationNumber?.ToString() ?? "",
                o.Status.ToString(),
                o.ScheduledDate?.ToString(DateFormat) ?? "",
                o.ScheduledDate is { } d && d.TimeOfDay != TimeSpan.Zero ? d.ToString("h:mm tt") : "",
                o.CompletedDate?.ToString(DateFormat) ?? "",
                observer is null ? "" : $"{observer.FirstName} {observer.LastName}".Trim(),
                observer?.Initials ?? "",
                o.Location?.Name ?? o.Form?.Location ?? "",
                o.Form?.PostMeetingDate?.ToString(DateFormat) ?? "",
                o.Form is null ? "Not started" : o.Form.Status,
                o.AppointmentType switch
                {
                    AppointmentType.Scheduled => "Scheduled",
                    AppointmentType.DropIn => "Drop-in",
                    _ => "",
                },
                o.MeetingType switch
                {
                    MeetingType.InPerson => "In person",
                    MeetingType.Virtual => "Virtual",
                    _ => "",
                },
                o.Notes ?? "",
            ]);
        }

        await RecordDownloadAsync("observation detail", semester, rows.Count - 1, ct);
        return rows;
    }

    private async Task RecordDownloadAsync(string report, Semester semester, int rowCount, CancellationToken ct)
    {
        await audit.RecordAsync(new AuditRecord(AuditActions.ReportDownload,
            $"Downloaded the {report} report for {semester.Name} ({rowCount} {(rowCount == 1 ? "row" : "rows")})",
            EntityType: "Report", EntityId: report,
            Details: new { Report = report, Semester = semester.Name, semester.SemesterId, Rows = rowCount }), ct: ct);
    }

    // Resolve once at the endpoint, then pass its ID to the report so rows, filename and audit agree.
    // An explicit missing ID never falls back to a different semester.
    public async Task<Semester?> GetSemesterAsync(int? semesterId = null, CancellationToken ct = default)
    {
        if (semesterId is null) return await semesters.CurrentAsync(ct);
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Semesters.AsNoTracking().FirstOrDefaultAsync(s => s.SemesterId == semesterId, ct);
    }

    // Used in the file name, so a download always says which term it covers.
    public async Task<string> CurrentSemesterNameAsync(CancellationToken ct = default) =>
        (await GetSemesterAsync(ct: ct))?.Name ?? "all";
}
