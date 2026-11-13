using Microsoft.EntityFrameworkCore;
using TutorObservations.Web.Data.Scheduling;

namespace TutorObservations.Web.Data.Tracking;

public class TrackingException(string message) : Exception(message);

// Reads and updates the tracking roster and observation forms for the current semester.
// Pages call this instead of using the DbContext directly, so the rules live in one place.
public sealed class TrackingService(IDbContextFactory<ApplicationDbContext> dbFactory, TimeProvider clock, SemesterService semesters)
{
    private DateTime Today => clock.GetLocalNow().Date;

    // The visible calendar range may include historical semesters. Completed observations
    // belong on the actual completed date, not also on their original appointment date.
    public async Task<List<ObservationCalendarEntry>> GetCalendarEventsAsync(
        DateTime startInclusive, DateTime endExclusive, CancellationToken ct = default)
    {
        if (endExclusive <= startInclusive)
            throw new ArgumentException("The calendar range must end after it starts.", nameof(endExclusive));

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var now = clock.GetLocalNow().DateTime;
        var entries = await db.Observations.AsNoTracking()
            .Select(o => new
            {
                o.ObservationId, o.TutorId, o.Tutor.FirstName, o.Tutor.LastName,
                o.ProgramAssistantId, o.Notes,
                // The appointment behind the observation, to tell a released claim from a cancelled
                // appointment and to see whether a released one is still free.
                SessionStatus = o.TutoringSession != null ? o.TutoringSession.Status : null,
                SessionStartsAt = o.TutoringSession != null ? (DateTime?)o.TutoringSession.StartsAt : null,
                SessionHasLiveObservation = o.TutoringSessionId != null && db.Observations.Any(live =>
                    live.TutoringSessionId == o.TutoringSessionId && live.Status == ObservationStatus.Scheduled),
                TutorStatus = o.Tutor.Status,
                // Progress matches the roster's numbered, dated completions for this semester,
                // including completions outside the visible calendar month.
                CompletedObservationCount = o.Tutor.Observations
                    .Where(completed => completed.SemesterId == o.SemesterId &&
                        completed.Status == ObservationStatus.Completed && completed.CompletedDate != null &&
                        (completed.ObservationNumber == 1 || completed.ObservationNumber == 2))
                    .Select(completed => completed.ObservationNumber).Distinct().Count(),
                o.Status, o.ObservationNumber,
                Date = o.Status == ObservationStatus.Completed
                    ? o.CompletedDate ?? (o.Form != null ? o.Form.ObservedAt : null) ?? o.ScheduledDate
                    : o.ScheduledDate,
                ObservedAt = o.Form != null ? o.Form.ObservedAt : null,
                FormObserver = o.Form != null ? o.Form.ObserverName : null,
                FormLocation = o.Form != null ? o.Form.Location : null,
                PaFirstName = o.ProgramAssistant != null ? o.ProgramAssistant.FirstName : null,
                PaLastName = o.ProgramAssistant != null ? o.ProgramAssistant.LastName : null,
                PaInitials = o.ProgramAssistant != null ? o.ProgramAssistant.Initials : null,
                LocationName = o.Location != null ? o.Location.Name : null,
                SemesterName = o.Semester != null ? o.Semester.Name : null,
            })
            .Where(o => o.Date != null && o.Date >= startInclusive && o.Date < endExclusive)
            .OrderBy(o => o.Date).ThenBy(o => o.LastName).ThenBy(o => o.FirstName)
            .ToListAsync(ct);

        return entries.Select(o =>
        {
            var date = o.Date!.Value;
            // Use the form's time only when it agrees with the official completion date.
            if (o.Status == ObservationStatus.Completed && o.ObservedAt is { } observed && observed.Date == date.Date)
                date = observed;

            var paName = $"{o.PaFirstName} {o.PaLastName}".Trim();
            var observer = o.Status == ObservationStatus.Completed && !string.IsNullOrWhiteSpace(o.FormObserver)
                ? o.FormObserver : !string.IsNullOrWhiteSpace(paName) ? paName : o.PaInitials;
            var location = o.Status == ObservationStatus.Completed && !string.IsNullOrWhiteSpace(o.FormLocation)
                ? o.FormLocation : o.LocationName;
            return new ObservationCalendarEntry(o.ObservationId, o.TutorId,
                string.IsNullOrWhiteSpace(o.FirstName) ? o.LastName : $"{o.LastName}, {o.FirstName}",
                date, o.Status, o.ObservationNumber,
                string.IsNullOrWhiteSpace(observer) ? "Unassigned" : observer,
                string.IsNullOrWhiteSpace(location) ? "Not specified" : location,
                o.SemesterName ?? "Not specified")
            {
                TutorStatus = o.TutorStatus,
                CompletedObservationCount = o.CompletedObservationCount,
                ProgramAssistantId = o.ProgramAssistantId,
                Notes = o.Notes,
                HasAppointment = o.SessionStatus is not null,
                AppointmentCancelled = o.Status == ObservationStatus.Canceled
                                       && o.SessionStatus == SessionStatus.Canceled,
                // Same definition as Find a Session. This entry is itself the cancelled observation.
                UpForGrabs = o.Status == ObservationStatus.Canceled
                             && o.SessionStatus is not null && o.SessionStartsAt is { } startsAt
                             && SchedulingRules.IsUpForGrabs(o.SessionStatus, startsAt,
                                 o.SessionHasLiveObservation, sessionHasCancelledObservation: true, now),
            };
        }).OrderBy(o => o.Date).ThenBy(o => o.TutorName).ToList();
    }

    // ---- Tracking grid ---------------------------------------------------------------------

    public async Task<List<TutorRow>> GetRowsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var semesterId = await CurrentSemesterIdAsync(ct);

        var tutors = await db.Tutors.AsNoTracking()
            .OrderBy(t => t.LastName).ThenBy(t => t.FirstName)
            .Select(t => new
            {
                t.TutorId, t.LastName, t.FirstName, t.User, t.Status, t.Notes,
                Completed = t.Observations
                    .Where(o => o.Status == ObservationStatus.Completed && o.ObservationNumber != null && o.SemesterId == semesterId)
                    .Select(o => new { o.ObservationNumber, o.CompletedDate })
                    .ToList(),
            })
            .ToListAsync(ct);

        return tutors.Select((t, i) => new TutorRow
        {
            Id = t.TutorId,
            Number = i + 1,
            LastName = t.LastName,
            FirstName = t.FirstName,
            User = t.User,
            Status = t.Status,
            StaffNotes = t.Notes ?? "",
            CompletedCount = t.Completed.Count,
            Observ1 = t.Completed.FirstOrDefault(o => o.ObservationNumber == 1)?.CompletedDate,
            Observ2 = t.Completed.FirstOrDefault(o => o.ObservationNumber == 2)?.CompletedDate,
        }).ToList();
    }

    // Every tutor but PAs, with a status for the Observe now picker and their soonest open booking.
    public async Task<List<ObserveNowRow>> ListObserveNowAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var semesterId = await CurrentSemesterIdAsync(ct);
        var today = Today;

        var tutors = await db.Tutors.AsNoTracking()
            .Where(t => t.Status != ObservationRules.StatusPa)
            .OrderBy(t => t.LastName).ThenBy(t => t.FirstName)
            .Select(t => new
            {
                t.TutorId, t.LastName, t.FirstName, t.User,
                Completed = t.Observations
                    .Where(o => o.SemesterId == semesterId && o.Status == ObservationStatus.Completed)
                    .Select(o => o.CompletedDate)
                    .ToList(),
                Booking = t.Observations
                    .Where(o => o.Status == ObservationStatus.Scheduled && o.ScheduledDate >= today)
                    .OrderBy(o => o.ScheduledDate)
                    .Select(o => new { o.ScheduledDate, Initials = o.ProgramAssistant != null ? o.ProgramAssistant.Initials : null })
                    .FirstOrDefault(),
            })
            .ToListAsync(ct);

        return tutors.Select(t =>
        {
            var last = t.Completed.Max();
            var (status, gapEnds) = ObserveNowRules.StatusFor(t.Completed.Count, last, today);
            var name = string.IsNullOrWhiteSpace(t.FirstName) ? t.LastName : $"{t.LastName}, {t.FirstName}";
            return new ObserveNowRow(t.TutorId, name, t.User, status, t.Completed.Count, last, gapEnds,
                t.Booking?.Initials, t.Booking?.ScheduledDate);
        }).ToList();
    }

    public async Task AddTutorAsync(TutorRow row, CancellationToken ct = default)
    {
        Validate(row);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await EnsureUsernameFreeAsync(db, row.User, exceptTutorId: null, ct);

        var tutor = new Tutor();
        CopyRoster(row, tutor);
        db.Tutors.Add(tutor);
        await db.SaveChangesAsync(ct);
        row.Id = tutor.TutorId;

        await SetObservationDatesAsync(db, tutor.TutorId, row, ct);
    }

    public async Task UpdateTutorAsync(TutorRow row, CancellationToken ct = default)
    {
        Validate(row);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var tutor = await db.Tutors.FindAsync([row.Id], ct) ?? throw new TrackingException("That tutor no longer exists.");
        await EnsureUsernameFreeAsync(db, row.User, row.Id, ct);

        CopyRoster(row, tutor);
        await db.SaveChangesAsync(ct);
        await SetObservationDatesAsync(db, tutor.TutorId, row, ct);
    }

    public async Task DeleteTutorAsync(int tutorId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // Observations and their forms are deleted with the tutor (cascade).
        await db.Tutors.Where(t => t.TutorId == tutorId).ExecuteDeleteAsync(ct);
    }

    // Observ 1 / Observ 2 typed into the grid: complete, add or undo the matching observation.
    private async Task SetObservationDatesAsync(ApplicationDbContext db, int tutorId, TutorRow row, CancellationToken ct)
    {
        if (row.Observ1 is { } o1 && row.Observ2 is { } o2 && o2.Date < o1.Date)
        {
            throw new TrackingException("Observ 2 can't be before Observ 1.");
        }

        var semesterId = await CurrentSemesterIdAsync(ct);
        var observations = await db.Observations.Include(o => o.Form)
            .Where(o => o.TutorId == tutorId && o.SemesterId == semesterId)
            .ToListAsync(ct);

        foreach (var (number, date) in new[] { (1, row.Observ1), (2, row.Observ2) })
        {
            var slot = observations.FirstOrDefault(o => o.ObservationNumber == number);
            if (date is { } d)
            {
                if (slot is null)
                {
                    db.Observations.Add(new Observation
                    {
                        TutorId = tutorId,
                        SemesterId = semesterId,
                        ObservationNumber = number,
                        ScheduledDate = d.Date,
                        CompletedDate = d.Date,
                        Status = ObservationStatus.Completed,
                        Notes = "Entered on the tracking grid.",
                    });
                }
                else
                {
                    slot.Status = ObservationStatus.Completed;
                    slot.CompletedDate = d.Date;
                    slot.ScheduledDate ??= d.Date;
                }
            }
            else if (slot is { Status: ObservationStatus.Completed })
            {
                if (slot.Form?.Status == FormStatus.Submitted)
                {
                    throw new TrackingException($"Observation {number} has a submitted form, so its date can't be cleared here.");
                }

                var enteredByHand = slot.ProgramAssistantId is null && slot.LocationId is null && slot.Form is null;
                if (enteredByHand)
                {
                    db.Observations.Remove(slot);
                }
                else
                {
                    slot.Status = ObservationStatus.Scheduled;
                    slot.CompletedDate = null;
                    slot.ObservationNumber = slot.Form is null ? null : number; // a draft form keeps its slot
                }
            }
        }
        await db.SaveChangesAsync(ct);
    }

    // ---- Observation form ------------------------------------------------------------------

    public async Task<Tutor?> GetTutorAsync(int tutorId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Tutors.AsNoTracking().FirstOrDefaultAsync(t => t.TutorId == tutorId, ct);
    }

    // The tabs the form shows for this tutor this semester.
    public async Task<FormTabs> ListFormTabsAsync(int tutorId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var semesterId = await CurrentSemesterIdAsync(ct);

        var observations = await db.Observations.AsNoTracking()
            .Where(o => o.TutorId == tutorId && o.SemesterId == semesterId)
            .Select(o => new { o.ObservationId, o.ObservationNumber, o.Status, o.ScheduledDate, HasForm = o.Form != null })
            .ToListAsync(ct);

        var open = observations
            .Where(o => o.ObservationNumber == null && o.Status == ObservationStatus.Scheduled)
            .OrderBy(o => o.ScheduledDate)
            .ToList();

        var tabs = observations
            .Where(o => o.ObservationNumber != null)
            .OrderBy(o => o.ObservationNumber)
            .Select(o => new FormTab(o.ObservationId, $"Observation {o.ObservationNumber}"))
            .Concat(open.Where(o => o.HasForm).Select(o => new FormTab(o.ObservationId, $"Draft · {o.ScheduledDate:M/d}")))
            .ToList();

        return new FormTabs(tabs, open.FirstOrDefault(o => !o.HasForm)?.ObservationId);
    }

    // The saved form of this tutor's observation, or a new one pre-filled from it. An id that is not
    // this tutor's, or none, gives a blank form for a new observation (ObservationId null).
    public async Task<LoadedForm> LoadFormAsync(int tutorId, int? observationId, CancellationToken ct = default)
    {
        if (observationId is not int id)
        {
            return new LoadedForm(null, new ObservationForm());
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var observation = await db.Observations
            .Include(o => o.Location)
            .Include(o => o.Form).ThenInclude(f => f!.Scores)
            .Include(o => o.Form).ThenInclude(f => f!.Tasks)
            .FirstOrDefaultAsync(o => o.ObservationId == id && o.TutorId == tutorId, ct);

        if (observation is null)
        {
            return new LoadedForm(null, new ObservationForm());
        }
        if (observation.Form is { } existing)
        {
            existing.Scores = existing.Scores.ToList();
            existing.Tasks = existing.Tasks.ToList();
            return new LoadedForm(id, existing);
        }
        return new LoadedForm(id, new ObservationForm
        {
            ObservedAt = observation.ScheduledDate,
            Location = observation.Location?.Name ?? "",
        });
    }

    // Saves a draft or submits the form. With no observation id, the first save creates a new
    // observation for the current semester, owned by observerProgramAssistantId (so it shows on that
    // person's My Schedule). Submitting completes it and numbers it (ObservationNumbering).
    public async Task<SavedForm> SaveFormAsync(int tutorId, int? observationId, ObservationForm form, string status,
        string? userId, string? userName, int? observerProgramAssistantId, CancellationToken ct = default)
    {
        if (status == FormStatus.Submitted && form.ObservedAt is null)
        {
            throw new TrackingException("Enter the date and time of the observation before submitting.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // The form comes back from the page detached, so the observation is loaded without it.
        var observation = observationId is int id
            ? await db.Observations.FirstOrDefaultAsync(o => o.ObservationId == id && o.TutorId == tutorId, ct)
            : null;

        if (observation is null)
        {
            observation = new Observation
            {
                TutorId = tutorId,
                SemesterId = await CurrentSemesterIdAsync(ct),
                ProgramAssistantId = observerProgramAssistantId,
                ScheduledDate = form.ObservedAt,
                Status = ObservationStatus.Scheduled,
            };
            db.Observations.Add(observation);
        }

        if (status == FormStatus.Submitted)
        {
            observation.Status = ObservationStatus.Completed;
            observation.CompletedDate = form.ObservedAt!.Value.Date;
            observation.ObservationNumber ??= await ObservationNumbering.NextAsync(db, tutorId, observation.SemesterId, ct);
        }

        form.Status = status;
        form.ObserverId ??= userId;
        form.ObserverName ??= userName;
        if (form.Id == 0)
        {
            form.Observation = observation;
            db.ObservationForms.Add(form);
        }
        else
        {
            form.ObservationId = observation.ObservationId;
            form.Observation = null!;
            db.ObservationForms.Update(form);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (status == FormStatus.Submitted)
        {
            // The unique (tutor, semester, number) index: someone completed one for this tutor at the same moment.
            throw new TrackingException("Someone else just completed an observation for this tutor. Save again.");
        }

        return new SavedForm(observation.ObservationId, observation.ObservationNumber);
    }

    // ---- Helpers ---------------------------------------------------------------------------

    private async Task<int?> CurrentSemesterIdAsync(CancellationToken ct) =>
        (await semesters.CurrentAsync(ct))?.SemesterId;

    private static void Validate(TutorRow row)
    {
        if (string.IsNullOrWhiteSpace(row.LastName))
        {
            throw new TrackingException("Last name is required.");
        }
        if (string.IsNullOrWhiteSpace(row.User))
        {
            throw new TrackingException("USER (Kent username) is required.");
        }
        if (row.Status is not (null or ObservationRules.StatusNew or ObservationRules.StatusPa))
        {
            throw new TrackingException("Status must be New, PA or empty.");
        }
    }

    private static async Task EnsureUsernameFreeAsync(ApplicationDbContext db, string user, int? exceptTutorId, CancellationToken ct)
    {
        var normalized = user.Trim().ToLowerInvariant();
        if (await db.Tutors.AnyAsync(t => t.User == normalized && t.TutorId != exceptTutorId, ct))
        {
            throw new TrackingException($"Another tutor already has the username '{normalized}'.");
        }
    }

    private static void CopyRoster(TutorRow row, Tutor tutor)
    {
        tutor.LastName = row.LastName.Trim();
        tutor.FirstName = row.FirstName.Trim();
        tutor.User = row.User.Trim().ToLowerInvariant();
        tutor.Status = row.Status;
        tutor.Notes = string.IsNullOrWhiteSpace(row.StaffNotes) ? null : row.StaffNotes.Trim();
    }
}
