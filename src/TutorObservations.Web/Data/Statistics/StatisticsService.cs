using Microsoft.EntityFrameworkCore;
using TutorObservations.Web.Data.Scheduling;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Web.Data.Statistics;

// Loads the current semester and hands it to SemesterStatistics. The roster rows come from
// TrackingService, so the page counts exactly the tutors and dates the lookup grid shows.
public sealed class StatisticsService(
    IDbContextFactory<ApplicationDbContext> factory,
    TrackingService tracking,
    SemesterService semesters,
    TimeProvider clock)
{
    // Null when no semester exists yet. The per-observer figures are for GA and Dept Head only:
    // the caller says whether the signed-in user is one, and without it none are returned.
    public async Task<SemesterStatisticsResult?> GetAsync(bool includeObservers, CancellationToken ct = default)
    {
        if (await semesters.CurrentAsync(ct) is not { } semester)
        {
            return null;
        }

        var now = clock.GetLocalNow().DateTime;
        var rows = await tracking.GetRowsAsync(ct);

        await using var db = await factory.CreateDbContextAsync(ct);
        var observations = await db.Observations.AsNoTracking()
            .Where(o => o.SemesterId == semester.SemesterId)
            .Select(o => new
            {
                o.Status, o.ScheduledDate, o.CompletedDate,
                Initials = o.ProgramAssistant != null ? o.ProgramAssistant.Initials : null,
                FirstName = o.ProgramAssistant != null ? o.ProgramAssistant.FirstName : null,
                LastName = o.ProgramAssistant != null ? o.ProgramAssistant.LastName : null,
                SessionStatus = o.TutoringSession != null ? o.TutoringSession.Status : null,
            })
            .ToListAsync(ct);

        // Appointments, not observations: one that was released twice is still one to pick up.
        var released = await db.TutoringSessions.AsNoTracking()
            .Where(s => s.Status == SessionStatus.Scheduled && s.StartsAt > now)
            .Where(s => db.Observations.Any(o => o.TutoringSessionId == s.Id && o.Status == ObservationStatus.Canceled))
            .Select(s => new
            {
                s.Status, s.StartsAt,
                Live = db.Observations.Any(o => o.TutoringSessionId == s.Id && o.Status == ObservationStatus.Scheduled),
            })
            .ToListAsync(ct);
        var upForGrabs = released.Count(s => SchedulingRules.IsUpForGrabs(
            s.Status, s.StartsAt, s.Live, sessionHasCancelledObservation: true, now));

        var facts = observations.Select(o => new ObservationFact(
            o.Status, o.ScheduledDate, o.CompletedDate,
            SemesterStatistics.ObserverName(o.FirstName, o.LastName, o.Initials),
            HasAppointment: o.SessionStatus is not null,
            AppointmentCancelled: o.Status == ObservationStatus.Canceled && o.SessionStatus == SessionStatus.Canceled)).ToList();

        return SemesterStatistics.Build(rows, facts, semester, now, upForGrabs, includeObservers);
    }
}
