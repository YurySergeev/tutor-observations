using Microsoft.EntityFrameworkCore;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Web.Data.Scheduling;

public sealed record SchedulingResult(bool Success, string? Error);

// Why an observation is being cancelled. Nothing extra is stored: afterwards the two are told apart
// by the linked appointment, which stays Scheduled when released and is Canceled otherwise.
public enum CancelKind
{
    // The observer cannot make it. The appointment stays on and goes up for grabs.
    Released,
    // The student or tutor cancelled the appointment itself, so nobody can claim it.
    AppointmentCancelled,
}

// One of the signed-in observer's own observations, as My Schedule shows it.
public sealed record MyObservationRow(
    int ObservationId,
    string TutorName,
    DateTime? StartsAt,
    DateTime? EndsAt,
    string? Course,
    string? Location,
    int? ObservationNumber,
    ObservationStatus Status,
    DateTime? CompletedDate,
    string? Notes,
    bool IsOverdue,
    bool AppointmentCancelled);

// One appointment as the scheduling board shows it, already judged for the signed-in observer.
// TutorStatus, CompletedCount and Priority describe the tutor in the appointment's own semester.
// UpForGrabs: an observer released it and nobody has picked it up (SchedulingRules.IsUpForGrabs).
public sealed record SessionRow(
    int SessionId,
    int TutorId,
    string TutorName,
    DateTime StartsAt,
    DateTime EndsAt,
    string? Course,
    string? Location,
    string? ObserverInitials,
    bool IsMine,
    bool Claimable,
    string? Reason,
    bool FitsAvailability,
    bool IsOverdue,
    string? TutorStatus,
    int CompletedCount,
    int Priority,
    bool UpForGrabs,
    string? ReleasedByInitials);

// The only thing that writes scheduling state. Every decision comes from SchedulingRules;
// this adds the database reads the rules need and settles races with the filtered unique indexes.
public class SchedulingService(IDbContextFactory<ApplicationDbContext> factory, SemesterService semesters)
{
    public async Task<SchedulingResult> ClaimAsync(int sessionId, int programAssistantId, DateTime now)
    {
        await using var db = await factory.CreateDbContextAsync();

        var session = await db.TutoringSessions.FirstOrDefaultAsync(s => s.Id == sessionId);
        if (session is null)
        {
            return new SchedulingResult(false, "That appointment no longer exists.");
        }

        // Resolved from the session's own date rather than today, which matters for an appointment
        // booked across a semester boundary. TrackingService scopes every query by semester, so a
        // claim with no SemesterId would be invisible to the grid and to the two-per-semester count.
        var semesterId = (await semesters.ForDateAsync(session.StartsAt))?.SemesterId;

        var tutorRow = await BuildTutorRowAsync(db, session.TutorId, semesterId);
        if (tutorRow is null)
        {
            return new SchedulingResult(false, "That tutor is not on the roster.");
        }

        var booked = await db.Observations
            .Where(o => o.ProgramAssistantId == programAssistantId
                     && o.Status == ObservationStatus.Scheduled
                     && o.TutoringSession != null)
            .Select(o => new { o.TutoringSession!.StartsAt, o.TutoringSession!.EndsAt })
            .ToListAsync();

        var decision = SchedulingRules.CanClaim(
            new SessionFacts(session.Id, session.StartsAt, session.EndsAt, session.Status),
            tutorRow,
            new ObserverFacts(programAssistantId, booked.Select(b => (b.StartsAt, b.EndsAt)).ToList()),
            tutorHasLiveObservation: await db.Observations.AnyAsync(o =>
                o.TutorId == session.TutorId
                && o.Status == ObservationStatus.Scheduled
                && o.TutoringSessionId != null),
            sessionHasLiveObservation: await db.Observations.AnyAsync(o =>
                o.TutoringSessionId == sessionId
                && o.Status == ObservationStatus.Scheduled),
            now);

        if (!decision.Allowed)
        {
            return new SchedulingResult(false, decision.Reason);
        }

        db.Observations.Add(new Observation
        {
            TutorId = session.TutorId,
            ProgramAssistantId = programAssistantId,
            TutoringSessionId = session.Id,
            SemesterId = semesterId,
            ScheduledDate = session.StartsAt,
            Status = ObservationStatus.Scheduled,
        });

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // A filtered unique index rejected it: someone claimed this appointment or tutor first.
            return new SchedulingResult(false, "Someone just claimed this appointment.");
        }

        return new SchedulingResult(true, null);
    }

    // Every appointment in the window, judged for this observer by the same SchedulingRules the
    // claim path uses, so the board can never offer something ClaimAsync would then refuse.
    public async Task<List<SessionRow>> ListBoardAsync(int observerId, DateTime from, DateTime to, DateTime now)
    {
        await using var db = await factory.CreateDbContextAsync();

        var sessions = await db.TutoringSessions.AsNoTracking()
            .Where(s => s.StartsAt >= from && s.StartsAt < to)
            .OrderBy(s => s.StartsAt)
            .ToListAsync();

        if (sessions.Count == 0)
        {
            return [];
        }

        var sessionIds = sessions.Select(s => s.Id).ToList();
        var tutorIds = sessions.Select(s => s.TutorId).Distinct().ToList();

        var tutors = await db.Tutors.AsNoTracking()
            .Where(t => tutorIds.Contains(t.TutorId))
            .ToDictionaryAsync(t => t.TutorId);

        // Live observations on these appointments, with the observer's initials for display.
        var live = await db.Observations.AsNoTracking()
            .Where(o => o.TutoringSessionId != null
                     && sessionIds.Contains(o.TutoringSessionId!.Value)
                     && o.Status == ObservationStatus.Scheduled)
            .Select(o => new
            {
                SessionId = o.TutoringSessionId!.Value,
                o.ProgramAssistantId,
                Initials = o.ProgramAssistant != null ? o.ProgramAssistant.Initials : null,
            })
            .ToDictionaryAsync(x => x.SessionId);

        // Cancelled observations on these appointments: the most recent one per appointment says
        // who released it. Whether that makes it "up for grabs" is decided per row below.
        var releasedBy = (await db.Observations.AsNoTracking()
                .Where(o => o.TutoringSessionId != null
                         && sessionIds.Contains(o.TutoringSessionId!.Value)
                         && o.Status == ObservationStatus.Canceled)
                .Select(o => new
                {
                    SessionId = o.TutoringSessionId!.Value,
                    o.ObservationId,
                    Initials = o.ProgramAssistant != null ? o.ProgramAssistant.Initials : null,
                })
                .ToListAsync())
            .GroupBy(x => x.SessionId)
            .ToDictionary(g => g.Key, g => g.MaxBy(x => x.ObservationId)!.Initials);

        // Completed observations per tutor, so the rules see the same counts as the tracking grid.
        // Each session only counts the ones in its own semester (picked below).
        var completed = await db.Observations.AsNoTracking()
            .Where(o => tutorIds.Contains(o.TutorId) && o.Status == ObservationStatus.Completed)
            .Select(o => new { o.TutorId, o.SemesterId, o.ObservationNumber, o.CompletedDate })
            .ToListAsync();

        var allSemesters = await semesters.AllAsync();

        var tutorsWithLiveClaim = await db.Observations.AsNoTracking()
            .Where(o => tutorIds.Contains(o.TutorId)
                     && o.Status == ObservationStatus.Scheduled
                     && o.TutoringSessionId != null)
            .Select(o => o.TutorId)
            .ToListAsync();
        var liveByTutor = tutorsWithLiveClaim.ToHashSet();

        var booked = await db.Observations.AsNoTracking()
            .Where(o => o.ProgramAssistantId == observerId
                     && o.Status == ObservationStatus.Scheduled
                     && o.TutoringSession != null)
            .Select(o => new { o.TutoringSession!.StartsAt, o.TutoringSession!.EndsAt })
            .ToListAsync();
        var observerFacts = new ObserverFacts(observerId, booked.Select(b => (b.StartsAt, b.EndsAt)).ToList());

        var blocks = await db.ObserverAvailabilities.AsNoTracking()
            .Where(a => a.ProgramAssistantId == observerId)
            .ToListAsync();

        var rows = new List<SessionRow>(sessions.Count);
        foreach (var session in sessions)
        {
            if (!tutors.TryGetValue(session.TutorId, out var tutor))
            {
                continue;   // An appointment whose tutor left the roster.
            }

            var semesterId = SemesterService.ForDate(allSemesters, session.StartsAt)?.SemesterId;
            var mine = completed.Where(c => c.TutorId == tutor.TutorId && c.SemesterId == semesterId).ToList();
            var tutorRow = new TutorRow
            {
                Id = tutor.TutorId,
                LastName = tutor.LastName,
                FirstName = tutor.FirstName,
                User = tutor.User,
                Status = tutor.Status,
                Observ1 = mine.FirstOrDefault(c => c.ObservationNumber == 1)?.CompletedDate,
                Observ2 = mine.FirstOrDefault(c => c.ObservationNumber == 2)?.CompletedDate,
                CompletedCount = mine.Count,
            };

            live.TryGetValue(session.Id, out var claim);

            var decision = SchedulingRules.CanClaim(
                new SessionFacts(session.Id, session.StartsAt, session.EndsAt, session.Status),
                tutorRow,
                observerFacts,
                tutorHasLiveObservation: liveByTutor.Contains(tutor.TutorId),
                sessionHasLiveObservation: claim is not null,
                now);

            var upForGrabs = SchedulingRules.IsUpForGrabs(
                session.Status, session.StartsAt,
                sessionHasLiveObservation: claim is not null,
                sessionHasCancelledObservation: releasedBy.ContainsKey(session.Id),
                now);

            rows.Add(new SessionRow(
                SessionId: session.Id,
                TutorId: tutor.TutorId,
                TutorName: tutorRow.TutorName,
                StartsAt: session.StartsAt,
                EndsAt: session.EndsAt,
                Course: session.Course,
                Location: session.Location,
                ObserverInitials: claim?.Initials,
                IsMine: claim is not null && claim.ProgramAssistantId == observerId,
                Claimable: decision.Allowed,
                Reason: decision.Reason,
                FitsAvailability: blocks.Count == 0 || blocks.Any(b =>
                    b.Day == session.StartsAt.DayOfWeek
                    && b.StartTime <= TimeOnly.FromDateTime(session.StartsAt)
                    && TimeOnly.FromDateTime(session.EndsAt) <= b.EndTime),
                IsOverdue: claim is not null && session.EndsAt < now,
                TutorStatus: tutorRow.Status,
                CompletedCount: tutorRow.CompletedCount,
                Priority: SessionPriority.For(tutorRow),
                UpForGrabs: upForGrabs,
                ReleasedByInitials: upForGrabs ? releasedBy[session.Id] : null));
        }

        return rows;
    }

    // Observers are identified by ProgramAssistantId everywhere, but GAs and Dept Heads may have
    // no roster row. The first time such a person uses the scheduler, give them one. Initials are
    // uniquely indexed, so a clash falls back to appending a number.
    //
    // Returns null when no account has this id: it was deleted while its sign-in cookie was still
    // valid, or the cookie came from another local database. Pages send the person to Login then,
    // instead of failing on the ProgramAssistants -> AspNetUsers foreign key.
    public async Task<int?> GetOrCreateObserverIdAsync(string applicationUserId, string displayName)
    {
        await using var db = await factory.CreateDbContextAsync();

        var existing = await db.ProgramAssistants
            .FirstOrDefaultAsync(p => p.ApplicationUserId == applicationUserId);
        if (existing is not null)
        {
            return existing.ProgramAssistantId;
        }

        var account = await db.Users
            .Where(u => u.Id == applicationUserId)
            .Select(u => new { u.DisplayName })
            .FirstOrDefaultAsync();
        if (account is null)
        {
            return null;
        }

        // Prefer the account's DisplayName. Callers usually pass User.Identity.Name, which is the
        // username, so "ga@example.com" would otherwise become the initials "GC".
        var name = Pick(account.DisplayName) ?? Pick(displayName) ?? "Observer";
        var parts = name.Split([' ', ',', '.'], StringSplitOptions.RemoveEmptyEntries);
        var first = parts.Length > 1 ? parts[0] : name;
        var last = parts.Length > 1 ? parts[^1] : "";

        var baseInitials = string.Concat(parts.Take(3).Select(p => char.ToUpperInvariant(p[0])));
        if (baseInitials.Length == 0)
        {
            baseInitials = "OB";
        }

        var initials = baseInitials;
        for (var suffix = 2; await db.ProgramAssistants.AnyAsync(p => p.Initials == initials); suffix++)
        {
            initials = $"{baseInitials}{suffix}";
        }

        var observer = new ProgramAssistant
        {
            FirstName = first,
            LastName = last,
            Initials = initials,
            ApplicationUserId = applicationUserId,
        };
        db.ProgramAssistants.Add(observer);
        await db.SaveChangesAsync();

        return observer.ProgramAssistantId;

        // An email address is a username, not a name: initials taken from it are meaningless.
        static string? Pick(string? candidate)
        {
            var trimmed = candidate?.Trim();
            return string.IsNullOrEmpty(trimmed) || trimmed.Contains('@') ? null : trimmed;
        }
    }

    // GA and Dept Head only; the caller enforces that. Rule 8 is re-run for the new observer,
    // because moving an observation can put someone in two rooms at once just as a claim can.
    public async Task<SchedulingResult> ReassignAsync(int sessionId, int newProgramAssistantId, DateTime now)
    {
        await using var db = await factory.CreateDbContextAsync();

        var observation = await db.Observations
            .Include(o => o.TutoringSession)
            .FirstOrDefaultAsync(o => o.TutoringSessionId == sessionId && o.Status == ObservationStatus.Scheduled);

        if (observation?.TutoringSession is not { } session)
        {
            return new SchedulingResult(false, "There is no scheduled observation on this appointment.");
        }

        var clash = await db.Observations.AnyAsync(o =>
            o.ProgramAssistantId == newProgramAssistantId
            && o.Status == ObservationStatus.Scheduled
            && o.TutoringSessionId != sessionId
            && o.TutoringSession != null
            && o.TutoringSession.StartsAt < session.EndsAt
            && session.StartsAt < o.TutoringSession.EndsAt);

        if (clash)
        {
            return new SchedulingResult(false, "That observer already has an observation at this time.");
        }

        observation.ProgramAssistantId = newProgramAssistantId;
        await db.SaveChangesAsync();

        return new SchedulingResult(true, null);
    }

    // Everything this observer owns, scheduled first and then finished work, most recent first.
    // Includes observations loaded from the old workbook, which have no appointment behind them.
    public async Task<List<MyObservationRow>> ListMineAsync(int observerId, DateTime now)
    {
        await using var db = await factory.CreateDbContextAsync();

        var mine = await db.Observations.AsNoTracking()
            .Where(o => o.ProgramAssistantId == observerId)
            .Include(o => o.Tutor)
            .Include(o => o.Location)
            .Include(o => o.TutoringSession)
            .ToListAsync();

        return mine
            .Select(o =>
            {
                var startsAt = o.TutoringSession?.StartsAt ?? o.ScheduledDate;
                return new MyObservationRow(
                    ObservationId: o.ObservationId,
                    TutorName: o.Tutor.TutorName,
                    StartsAt: startsAt,
                    EndsAt: o.TutoringSession?.EndsAt,
                    Course: o.TutoringSession?.Course,
                    Location: o.Location?.Name ?? o.TutoringSession?.Location,
                    ObservationNumber: o.ObservationNumber,
                    Status: o.Status,
                    CompletedDate: o.CompletedDate,
                    Notes: o.Notes,
                    IsOverdue: o.Status == ObservationStatus.Scheduled
                               && (o.TutoringSession?.EndsAt ?? startsAt) is { } ends
                               && ends < now,
                    AppointmentCancelled: o.Status == ObservationStatus.Canceled
                                          && o.TutoringSession?.Status == SessionStatus.Canceled);
            })
            // Scheduled soonest-first so the next thing to do is at the top; finished newest-first.
            .OrderBy(r => r.Status == ObservationStatus.Scheduled ? 0 : 1)
            .ThenBy(r => r.Status == ObservationStatus.Scheduled ? r.StartsAt : DateTime.MaxValue)
            .ThenByDescending(r => r.CompletedDate ?? r.StartsAt)
            .ToList();
    }

    // Keyed on the observation rather than the appointment, because observations loaded from the old
    // workbook have no appointment behind them and must still be closeable.
    //
    // Only the assigned observer may cancel, or a GA / Dept Head for anyone (actorIsAdmin). The check
    // is here, where the work is done, so a page cannot skip it by showing a button.
    //   Released:             needs a reason; the appointment is untouched and goes up for grabs.
    //   AppointmentCancelled: the appointment is cancelled too, so nobody can claim it. A later
    //                         Navigate import that still lists it sets it back to Scheduled.
    public async Task<SchedulingResult> CancelAsync(
        int observationId, CancelKind kind, string? reason, int actorObserverId, bool actorIsAdmin, DateTime now)
    {
        await using var db = await factory.CreateDbContextAsync();

        var observation = await db.Observations
            .Include(o => o.TutoringSession)
            .FirstOrDefaultAsync(o => o.ObservationId == observationId && o.Status == ObservationStatus.Scheduled);

        if (observation is null)
        {
            return new SchedulingResult(false, "That observation is no longer scheduled.");
        }
        if (!actorIsAdmin && observation.ProgramAssistantId != actorObserverId)
        {
            return new SchedulingResult(false, "You can only cancel your own observations.");
        }
        if (kind == CancelKind.Released && string.IsNullOrWhiteSpace(reason))
        {
            return new SchedulingResult(false, "Give a reason for cancelling.");
        }

        observation.Status = ObservationStatus.Canceled;
        observation.ObservationNumber = null;
        observation.Notes = string.IsNullOrWhiteSpace(reason) ? AppointmentCancelledReason : reason.Trim();

        // Workbook history has no appointment behind it, so only the observation changes.
        if (kind == CancelKind.AppointmentCancelled && observation.TutoringSession is { } session)
        {
            session.Status = SessionStatus.Canceled;
        }

        await db.SaveChangesAsync();
        return new SchedulingResult(true, null);
    }

    public const string AppointmentCancelledReason = "Appointment cancelled by the student or tutor.";

    public Task<SchedulingResult> MarkNoShowAsync(int observationId, DateTime now) =>
        CloseAsync(observationId, ObservationStatus.NoShow, now);

    public Task<SchedulingResult> CompleteAsync(int observationId, DateTime now) =>
        CloseAsync(observationId, ObservationStatus.Completed, now);

    // Completed and no-show, which both need the appointment to have started. Like cancelling, they
    // are terminal. Completing gives the observation its number (highest + 1, see
    // ObservationNumbering); a no-show leaves it without one.
    private async Task<SchedulingResult> CloseAsync(int observationId, ObservationStatus target, DateTime now)
    {
        await using var db = await factory.CreateDbContextAsync();

        var observation = await db.Observations
            .Include(o => o.TutoringSession)
            .FirstOrDefaultAsync(o => o.ObservationId == observationId && o.Status == ObservationStatus.Scheduled);

        if (observation is null)
        {
            return new SchedulingResult(false, "That observation is no longer scheduled.");
        }

        // Workbook history has no appointment, so fall back to the date recorded on the observation.
        var startsAt = observation.TutoringSession?.StartsAt ?? observation.ScheduledDate;
        if (startsAt is { } start && now < start)
        {
            return new SchedulingResult(false, "This appointment has not started yet.");
        }

        observation.Status = target;

        if (target == ObservationStatus.Completed)
        {
            observation.CompletedDate = now;
            observation.ObservationNumber ??= await ObservationNumbering.NextAsync(db, observation.TutorId, observation.SemesterId);
        }
        else
        {
            observation.ObservationNumber = null;
        }

        await db.SaveChangesAsync();
        return new SchedulingResult(true, null);
    }

    // The rules work on the same TutorRow the tracking grid uses, so both count observations
    // the same way: completed only, numbered 1 and 2, in one semester.
    private static async Task<TutorRow?> BuildTutorRowAsync(ApplicationDbContext db, int tutorId, int? semesterId)
    {
        var tutor = await db.Tutors.AsNoTracking().FirstOrDefaultAsync(t => t.TutorId == tutorId);
        if (tutor is null)
        {
            return null;
        }

        var completed = await db.Observations.AsNoTracking()
            .Where(o => o.TutorId == tutorId && o.SemesterId == semesterId && o.Status == ObservationStatus.Completed)
            .Select(o => new { o.ObservationNumber, o.CompletedDate })
            .ToListAsync();

        return new TutorRow
        {
            Id = tutor.TutorId,
            LastName = tutor.LastName,
            FirstName = tutor.FirstName,
            User = tutor.User,
            Status = tutor.Status,
            Observ1 = completed.FirstOrDefault(c => c.ObservationNumber == 1)?.CompletedDate,
            Observ2 = completed.FirstOrDefault(c => c.ObservationNumber == 2)?.CompletedDate,
        };
    }
}
