using Microsoft.AspNetCore.Mvc;

namespace TutorObservations.Web.Data.Reports;

// Downloads are plain GET endpoints rather than Blazor components, so the browser saves the file
// itself: no JavaScript, no circuit, and the same shape as the DownloadPersonalData endpoint the
// Identity scaffolding ships with.
public static class ReportEndpoints
{
    public static IEndpointRouteBuilder MapReportEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/reports")
            .RequireAuthorization(policy =>
                policy.RequireRole(Roles.GraduateAssistant, Roles.DepartmentHead));

        var logger = endpoints.ServiceProvider
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger("ReportExport");

        group.MapGet("/tutor-progress.csv", async (
            HttpContext context,
            [FromServices] ReportService reports,
            [FromQuery(Name = "semester")] int? semesterId,
            CancellationToken ct) =>
        {
            var semester = await reports.GetSemesterAsync(semesterId, ct);
            if (semester is null) return Results.NotFound("That semester could not be found.");

            var rows = await reports.TutorProgressAsync(semester.SemesterId, ct);

            // FERPA data leaving the app: record who took it and when.
            logger.LogInformation("{User} exported the tutor progress report for {Semester}.",
                context.User.Identity?.Name, semester.Name);

            return Results.File(
                CsvWriter.Build(rows),
                "text/csv",
                $"tutor-progress-{Slug(semester.Name)}.csv");
        });

        group.MapGet("/observations.csv", async (
            HttpContext context,
            [FromServices] ReportService reports,
            [FromQuery(Name = "semester")] int? semesterId,
            CancellationToken ct) =>
        {
            var semester = await reports.GetSemesterAsync(semesterId, ct);
            if (semester is null) return Results.NotFound("That semester could not be found.");

            var rows = await reports.ObservationDetailAsync(semester.SemesterId, ct);

            logger.LogInformation("{User} exported the observation detail report for {Semester}.",
                context.User.Identity?.Name, semester.Name);

            return Results.File(
                CsvWriter.Build(rows),
                "text/csv",
                $"observations-{Slug(semester.Name)}.csv");
        });

        return endpoints;
    }

    // "Fall 2026" becomes "fall-2026", so the file name is safe on every platform.
    private static string Slug(string name) =>
        string.Concat(name.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-')).Trim('-');
}
