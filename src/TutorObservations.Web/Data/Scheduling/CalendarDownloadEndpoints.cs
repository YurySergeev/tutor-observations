using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace TutorObservations.Web.Data.Scheduling;

public static class CalendarDownloadEndpoints
{
    public static string DownloadPath(int observationId) =>
        FormattableString.Invariant($"calendar/observations/{observationId}.ics");

    public static IEndpointRouteBuilder MapCalendarDownloads(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/calendar/observations/{observationId:int}.ics", DownloadAsync)
            .RequireAuthorization(policy =>
                policy.RequireRole(Roles.ProgramAssistant, Roles.GraduateAssistant, Roles.DepartmentHead));
        return endpoints;
    }

    private static async Task<IResult> DownloadAsync(int observationId, HttpContext context,
        IDbContextFactory<ApplicationDbContext> factory, TimeProvider clock, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId)) return Results.Forbid();

        var isAdmin = context.User.IsInRole(Roles.GraduateAssistant) || context.User.IsInRole(Roles.DepartmentHead);
        await using var db = await factory.CreateDbContextAsync(ct);
        var claim = await db.Observations.AsNoTracking()
            .Where(o => o.ObservationId == observationId && o.Status == ObservationStatus.Scheduled
                && o.TutoringSession != null && o.TutoringSession.Status == SessionStatus.Scheduled
                && o.ProgramAssistant != null && (isAdmin || o.ProgramAssistant.ApplicationUserId == userId))
            .Select(o => new
            {
                o.Tutor.FirstName, o.Tutor.LastName,
                o.TutoringSession!.StartsAt, o.TutoringSession.EndsAt, o.TutoringSession.Course,
                Location = o.Location != null ? o.Location.Name : o.TutoringSession.Location,
            })
            .SingleOrDefaultAsync(ct);

        // Use the same response for unavailable observations and observations belonging to someone else.
        if (claim is null || ObservationCalendarFile.GetUtcTimes(claim.StartsAt, claim.EndsAt) is not { } times)
            return Results.NotFound();

        var tutorName = string.IsNullOrWhiteSpace(claim.FirstName) ? claim.LastName : $"{claim.LastName}, {claim.FirstName}";
        return Results.File(
            ObservationCalendarFile.Build(observationId, times.Start, times.End, clock.GetUtcNow(), tutorName, claim.Course, claim.Location),
            "text/calendar; charset=utf-8",
            FormattableString.Invariant($"observation-{observationId}.ics"));
    }
}
