using Microsoft.EntityFrameworkCore;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Web.Data.Reports;

// Turns the semester's data into rows of strings, ready for CsvWriter.
//
// Deliberately carries no written feedback from the observation form: DidWell, CouldImprove, Goal,
// ActionStep and Summary are a tutor's performance criticism, and a spreadsheet of that on someone's
// laptop is outside every control the app has. See docs/plans/csv-export-plan.md.
public class ReportService(IDbContextFactory<ApplicationDbContext> factory, TrackingService tracking, TimeProvider clock)
{
    private const string DateFormat = "M/d/yyyy";

    public async Task<List<string[]>> TutorProgressAsync(CancellationToken ct = default)
    {
        List<string[]> rows =
        [
            ["#", "Last Name", "First Name", "Kent Username", "Status",
             "Observation 1", "Observation 2", "Completed", "Staff Notes"],
        ];

        foreach (var t in await tracking.GetRowsAsync(ct))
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

        return rows;
    }

    public async Task<List<string[]>> ObservationDetailAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);

        var observations = await db.Observations.AsNoTracking()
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
             "Location", "Post-Observation Meeting", "Form Status", "Notes"],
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
                o.Notes ?? "",
            ]);
        }

        return rows;
    }

    // Used in the file name, so a download always says which term it covers.
    public async Task<string> CurrentSemesterNameAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);

        var today = clock.GetLocalNow().Date;
        var semesters = await db.Semesters.AsNoTracking().OrderByDescending(s => s.StartDate).ToListAsync(ct);

        var current = semesters.FirstOrDefault(s => s.StartDate <= today && today <= s.EndDate)
                      ?? semesters.FirstOrDefault(s => s.StartDate <= today)
                      ?? semesters.FirstOrDefault();

        return current?.Name ?? "all";
    }
}
