using Microsoft.EntityFrameworkCore;
using TutorObservations.Web.Data.Audit;
using TutorObservations.Web.Data.Scheduling;

namespace TutorObservations.Web.Data.Tracking;

public class TrackingException(string message) : Exception(message);

// Reads and updates the tracking roster and observation forms for the current semester.
// Pages call this instead of using the DbContext directly, so the rules live in one place.
// Adding, editing, deleting and taking tutors off the roster are for GAs and the Dept Head only,
// checked here as well as on the page.
public sealed class TrackingService(IDbContextFactory<ApplicationDbContext> dbFactory, TimeProvider clock, SemesterService semesters, AuditLog audit,
    ICurrentUser currentUser)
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

    public async Task<List<TutorRow>> GetRowsAsync(CancellationToken ct = default) =>
        await LoadRowsAsync(await CurrentSemesterIdAsync(ct), ct);

    // Historical statistics read that semester's roster, with completion dates from that semester.
    // Editing the roster still goes through the current-semester methods below.
    public Task<List<TutorRow>> GetRowsForSemesterAsync(int semesterId, CancellationToken ct = default) =>
        LoadRowsAsync(semesterId, ct);

    private async Task<List<TutorRow>> LoadRowsAsync(int? semesterId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var tutors = await SemesterRoster.TutorsOn(db, semesterId).AsNoTracking()
            .OrderBy(t => t.LastName).ThenBy(t => t.FirstName)
            .Select(t => new
            {
                t.TutorId, t.LastName, t.FirstName, t.User, t.Status, t.Notes, t.Version,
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
            Version = t.Version,
        }).ToList();
    }

    // Every tutor on this semester's roster but PAs, with a status for the Observe now picker and
    // their soonest open booking.
    public async Task<List<ObserveNowRow>> ListObserveNowAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var semesterId = await CurrentSemesterIdAsync(ct);
        var today = Today;

        var tutors = await SemesterRoster.TutorsOn(db, semesterId).AsNoTracking()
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

    // A new tutor joins the current semester's roster. A username that is already saved, for a tutor
    // who is not on this semester's roster (back after a semester off), puts that tutor back on it
    // with the names and status typed here, instead of making a second tutor.
    public Task AddTutorAsync(TutorRow row, CancellationToken ct = default) =>
        AuditedAsync(AuditActions.TutorAdd, NameOf(row), null, async () =>
        {
            await RequireAdminAsync("add tutors");
            Validate(row);
            await RefuseDatesWithoutSemesterAsync(row, ct);
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var semester = await semesters.CurrentAsync(ct);
            var user = row.User.Trim().ToLowerInvariant();
            var saved = await db.Tutors.FirstOrDefaultAsync(t => t.User == user, ct);
            if (saved is not null)
            {
                if (semester is null || await SemesterRoster.IsOnAsync(db, semester.SemesterId, saved.TutorId, ct))
                {
                    throw new TrackingException($"Another tutor already has the username '{user}'.");
                }
                await PutBackOnRosterAsync(db, saved, row, semester, ct);
                return;
            }

            if (semester is not null)
            {
                await SemesterRoster.EnsureSavedAsync(db, semester.SemesterId, ct);
            }
            var tutor = new Tutor();
            CopyRoster(row, tutor);
            db.Tutors.Add(tutor);
            if (semester is not null)
            {
                db.SemesterTutors.Add(new SemesterTutor { SemesterId = semester.SemesterId, Tutor = tutor });
            }
            var entry = await audit.AddAsync(db, new AuditRecord(AuditActions.TutorAdd, $"Added {tutor.TutorName} ({tutor.User})",
                EntityType: nameof(Tutor),
                Details: new { Username = tutor.User, Status = StatusName(tutor.Status), Observ1 = Day(row.Observ1), Observ2 = Day(row.Observ2) }));
            await db.SaveChangesAsync(ct);
            row.Id = tutor.TutorId;
            await AuditLog.SetEntityIdAsync(db, entry, tutor.TutorId, ct);

            await SetObservationDatesAsync(db, tutor.TutorId, row, ct);
        });

    private async Task PutBackOnRosterAsync(ApplicationDbContext db, Tutor tutor, TutorRow row, Semester semester, CancellationToken ct)
    {
        await SemesterRoster.EnsureSavedAsync(db, semester.SemesterId, ct);
        var notes = tutor.Notes;
        CopyRoster(row, tutor);
        tutor.Notes ??= notes; // the add form starts with no notes; keep the saved ones
        tutor.Version = Guid.NewGuid();
        db.SemesterTutors.Add(new SemesterTutor { SemesterId = semester.SemesterId, TutorId = tutor.TutorId });
        await audit.AddAsync(db, new AuditRecord(AuditActions.TutorRosterAdd,
            $"Put {tutor.TutorName} ({tutor.User}) back on the {semester.Name} roster",
            EntityType: nameof(Tutor), EntityId: tutor.TutorId.ToString(),
            Details: new { Semester = semester.Name, Status = StatusName(tutor.Status) }));
        await db.SaveChangesAsync(ct);
        row.Id = tutor.TutorId;

        await SetObservationDatesAsync(db, tutor.TutorId, row, ct);
    }

    // Saved tutors who are not on the current semester's roster (they left, or are taking a semester
    // off), with the last semester they were on, for the grid's "Not on this semester's roster" list.
    public async Task<List<OffRosterTutor>> ListOffRosterAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await CurrentSemesterIdAsync(ct) is not { } semesterId)
        {
            return [];
        }
        var onRoster = SemesterRoster.TutorsOn(db, semesterId).Select(t => t.TutorId);
        return await db.Tutors.AsNoTracking()
            .Where(t => !onRoster.Contains(t.TutorId))
            .OrderBy(t => t.LastName).ThenBy(t => t.FirstName)
            .Select(t => new OffRosterTutor(
                t.TutorId,
                t.FirstName == "" ? t.LastName : t.LastName + ", " + t.FirstName,
                t.User,
                t.Status,
                db.SemesterTutors.Where(r => r.TutorId == t.TutorId)
                    .OrderByDescending(r => r.Semester.StartDate)
                    .Select(r => r.Semester.Name)
                    .FirstOrDefault()))
            .ToListAsync(ct);
    }

    // Puts a saved tutor back on the current semester's roster, as they were. Their name and status
    // are not changed; edit them in the grid afterwards if they need it.
    public Task ReturnToRosterAsync(int tutorId, CancellationToken ct = default) =>
        AuditedAsync(AuditActions.TutorRosterAdd, $"Tutor {tutorId}", tutorId, async () =>
        {
            await RequireAdminAsync("change the roster");
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var semester = await semesters.CurrentAsync(ct) ?? throw new TrackingException(SemesterService.NoSemesterYet);
            var tutor = await db.Tutors.AsNoTracking().FirstOrDefaultAsync(t => t.TutorId == tutorId, ct)
                ?? throw new TrackingException("That tutor no longer exists.");
            if (await SemesterRoster.IsOnAsync(db, semester.SemesterId, tutorId, ct))
            {
                return; // already back, from another tab
            }

            await SemesterRoster.EnsureSavedAsync(db, semester.SemesterId, ct);
            db.SemesterTutors.Add(new SemesterTutor { SemesterId = semester.SemesterId, TutorId = tutorId });
            await audit.AddAsync(db, new AuditRecord(AuditActions.TutorRosterAdd,
                $"Put {tutor.TutorName} ({tutor.User}) back on the {semester.Name} roster",
                EntityType: nameof(Tutor), EntityId: tutorId.ToString(),
                Details: new { Semester = semester.Name, Status = StatusName(tutor.Status) }));
            await db.SaveChangesAsync(ct);
        });

    // Takes the tutor off the current semester's roster. Nothing is deleted: their observations and
    // forms stay, and so does their place on earlier semesters' rosters.
    public Task RemoveFromRosterAsync(int tutorId, CancellationToken ct = default) =>
        AuditedAsync(AuditActions.TutorRosterRemove, $"Tutor {tutorId}", tutorId, async () =>
        {
            await RequireAdminAsync("change the roster");
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var semester = await semesters.CurrentAsync(ct)
                ?? throw new TrackingException(SemesterService.NoSemesterYet);
            var tutor = await db.Tutors.AsNoTracking().FirstOrDefaultAsync(t => t.TutorId == tutorId, ct)
                ?? throw new TrackingException("That tutor no longer exists.");

            await SemesterRoster.EnsureSavedAsync(db, semester.SemesterId, ct);
            var onRoster = await db.SemesterTutors.Where(r => r.SemesterId == semester.SemesterId).ToListAsync(ct);
            var entry = onRoster.FirstOrDefault(r => r.TutorId == tutorId);
            if (entry is null)
            {
                return; // already off, from another tab
            }
            if (onRoster.Count == 1)
            {
                throw new TrackingException($"{tutor.TutorName} is the only tutor on the {semester.Name} roster, so they can't be taken off.");
            }

            db.SemesterTutors.Remove(entry);
            await audit.AddAsync(db, new AuditRecord(AuditActions.TutorRosterRemove,
                $"Took {tutor.TutorName} ({tutor.User}) off the {semester.Name} roster",
                EntityType: nameof(Tutor), EntityId: tutorId.ToString(),
                Details: new { Semester = semester.Name, Status = StatusName(tutor.Status) }));
            await db.SaveChangesAsync(ct);
        });

    // The entry lists the fields that changed, old and new, including the two observation dates.
    public Task UpdateTutorAsync(TutorRow row, CancellationToken ct = default) =>
        AuditedAsync(AuditActions.TutorEdit, NameOf(row), row.Id, async () =>
        {
            await RequireAdminAsync("edit tutors");
            Validate(row);
            await RefuseDatesWithoutSemesterAsync(row, ct);
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var tutor = await db.Tutors.FindAsync([row.Id], ct) ?? throw new TrackingException("That tutor no longer exists.");
            // The grid row was loaded before someone else saved this tutor: theirs would be lost.
            if (tutor.Version != row.Version)
            {
                throw new TrackingException(ChangedElsewhere(tutor.TutorName));
            }
            await EnsureUsernameFreeAsync(db, row.User, row.Id, ct);

            var before = new { tutor.LastName, tutor.FirstName, tutor.User, tutor.Status, tutor.Notes, Name = tutor.TutorName };
            var (observ1, observ2) = await CompletedDatesAsync(db, tutor.TutorId, ct);

            CopyRoster(row, tutor);
            tutor.Version = Guid.NewGuid(); // the save checks the old value is still there
            var changes = AuditDetails.Changes(
                ("Last name", before.LastName, tutor.LastName),
                ("First name", before.FirstName, tutor.FirstName),
                ("Username", before.User, tutor.User),
                ("Status", StatusName(before.Status), StatusName(tutor.Status)),
                ("Staff notes", before.Notes, tutor.Notes),
                ("Observ 1", Day(observ1), Day(row.Observ1)),
                ("Observ 2", Day(observ2), Day(row.Observ2)));
            await audit.AddAsync(db, new AuditRecord(AuditActions.TutorEdit,
                changes is null ? $"Saved {tutor.TutorName} with no changes" : $"Edited {tutor.TutorName}: {string.Join(", ", changes.Keys)}",
                EntityType: nameof(Tutor), EntityId: tutor.TutorId.ToString(), Details: changes));

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Someone saved the same tutor between the check above and this save.
                throw new TrackingException(ChangedElsewhere(before.Name));
            }
            await SetObservationDatesAsync(db, tutor.TutorId, row, ct);
        });

    private static string ChangedElsewhere(string tutorName) =>
        $"Someone else changed {tutorName} while you were editing, so your edit wasn't saved. The list now shows their version; make your change again.";

    // For a tutor added by mistake. A tutor who has left is taken off the roster instead
    // (RemoveFromRosterAsync), which keeps their history.
    public Task DeleteTutorAsync(int tutorId, CancellationToken ct = default) =>
        AuditedAsync(AuditActions.TutorDelete, $"Tutor {tutorId}", tutorId, async () =>
        {
            await RequireAdminAsync("delete tutors");
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var tutor = await db.Tutors.FirstOrDefaultAsync(t => t.TutorId == tutorId, ct);
            if (tutor is null)
            {
                return;
            }

            var observations = await db.Observations.CountAsync(o => o.TutorId == tutorId, ct);

            // Observations, their forms and the tutor's roster places are deleted with the tutor
            // (cascade in the database).
            db.Tutors.Remove(tutor);
            await audit.AddAsync(db, new AuditRecord(AuditActions.TutorDelete,
                $"Deleted {tutor.TutorName} ({tutor.User}) and {observations} {(observations == 1 ? "observation" : "observations")}",
                EntityType: nameof(Tutor), EntityId: tutorId.ToString(),
                Details: new { Username = tutor.User, Status = StatusName(tutor.Status), Observations = observations }));
            await db.SaveChangesAsync(ct);
        });

    // How many observations deleting this tutor would delete with them, for the confirm step.
    public async Task<int> CountObservationsAsync(int tutorId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Observations.CountAsync(o => o.TutorId == tutorId, ct);
    }

    // Observ 1 / Observ 2 typed into the grid: complete, add or undo the matching observation.
    private async Task SetObservationDatesAsync(ApplicationDbContext db, int tutorId, TutorRow row, CancellationToken ct)
    {
        if (row.Observ1 is { } o1 && row.Observ2 is { } o2 && o2.Date < o1.Date)
        {
            throw new TrackingException("Observ 2 can't be before Observ 1.");
        }

        // With no semester there is nothing to set: dates were refused up front (RefuseDatesWithoutSemesterAsync).
        if (await CurrentSemesterIdAsync(ct) is not { } semesterId)
        {
            return;
        }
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
    // PreviousGoal is the goal from this tutor's latest submitted observation before this one.
    public async Task<LoadedForm> LoadFormAsync(int tutorId, int? observationId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        Observation? observation = null;

        if (observationId is int id)
        {
            observation = await db.Observations
                .Include(o => o.Location)
                .Include(o => o.Form).ThenInclude(f => f!.Scores)
                .Include(o => o.Form).ThenInclude(f => f!.Tasks)
                .FirstOrDefaultAsync(o => o.ObservationId == id && o.TutorId == tutorId, ct);

            if (observation is null)
            {
                return new LoadedForm(null, new ObservationForm());
            }
        }

        var previousGoal = await PreviousGoalAsync(db, tutorId, observation, ct);

        if (observation is null)
        {
            return new LoadedForm(null, new ObservationForm(), PreviousGoal: previousGoal);
        }

        if (observation.Form is { } existing)
        {
            existing.Scores = existing.Scores.ToList();
            existing.Tasks = existing.Tasks.ToList();
            return new LoadedForm(observation.ObservationId, existing, observation.MeetingType, previousGoal);
        }

        return new LoadedForm(observation.ObservationId, new ObservationForm
        {
            ObservedAt = observation.ScheduledDate,
            Location = observation.Location?.Name ?? "",
        }, observation.MeetingType, previousGoal);
    }

    // The tutor's latest submitted observation in the same semester, before this one. "This one" is
    // the observation being edited, or a new observation in the current semester. Numbers are per
    // semester, and only given on submit, so a scheduled Observation 2 still finds Observation 1.
    private async Task<PreviousGoal?> PreviousGoalAsync(ApplicationDbContext db, int tutorId, Observation? observation,
        CancellationToken ct)
    {
        var semesterId = observation is null ? await CurrentSemesterIdAsync(ct) : observation.SemesterId;
        var thisId = observation?.ObservationId;
        var thisNumber = observation?.ObservationNumber;

        return await db.Observations
            .AsNoTracking()
            .Where(o => o.TutorId == tutorId
                && o.SemesterId == semesterId
                && o.ObservationId != thisId
                && o.Status == ObservationStatus.Completed
                && o.ObservationNumber != null
                && (thisNumber == null || o.ObservationNumber < thisNumber)
                && o.Form != null
                && o.Form.Status == FormStatus.Submitted)
            .OrderByDescending(o => o.ObservationNumber)
            .Select(o => new PreviousGoal(o.Form!.Goal, o.Form.ActionStep1, o.Form.ActionStep2))
            .FirstOrDefaultAsync(ct);
    }

    // Saves a draft or submits the form. With no observation id, the first save creates a new
    // observation for the current semester, owned by observerProgramAssistantId (so it shows on that
    // person's My Schedule). Submitting completes it and numbers it (ObservationNumbering).
    // Recorded as a draft save or a submit, with which observation; never the written feedback.
    public async Task<SavedForm> SaveFormAsync(int tutorId, int? observationId, ObservationForm form, string status,
    string? userId, string? userName, int? observerProgramAssistantId, bool dropIn = false,
    CancellationToken ct = default, MeetingType? meetingType = null)
    {
        var action = status == FormStatus.Submitted ? AuditActions.FormSubmit : AuditActions.FormSaveDraft;
        string tutorName;
        await using (var lookup = await dbFactory.CreateDbContextAsync(ct))
        {
            tutorName = await lookup.Tutors.Where(t => t.TutorId == tutorId)
                .Select(t => t.FirstName == "" ? t.LastName : t.LastName + ", " + t.FirstName)
                .FirstOrDefaultAsync(ct) ?? $"Tutor {tutorId}";
        }

        SavedForm? saved = null;
        await AuditedAsync(action, $"Form for {tutorName}", observationId, async () =>
            saved = await SaveFormCoreAsync(tutorId, tutorName, observationId, form, status, userId, userName, observerProgramAssistantId, dropIn, meetingType, action, ct),
            nameof(Observation));
        return saved!;
    }

    private async Task<SavedForm> SaveFormCoreAsync(int tutorId, string tutorName, int? observationId, ObservationForm form, string status,
        string? userId, string? userName, int? observerProgramAssistantId, bool dropIn, MeetingType? meetingType, string action, CancellationToken ct)
    {
        if (status == FormStatus.Submitted && form.ObservedAt is null)
        {
            throw new TrackingException("Enter the date and time of the observation before submitting.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // A submitted form is an evaluation on record: it stays submitted, and only the person who
        // wrote it, a GA or the Dept Head can change it. The form's saved state is read here, never
        // taken from the page's copy, and the person who wrote it stays its observer.
        var wasSubmitted = false;
        var (pageVersion, pageStatus) = (form.Version, form.Status);
        if (form.Id != 0)
        {
            var savedForm = await db.ObservationForms.AsNoTracking()
                .Where(f => f.Id == form.Id)
                .Select(f => new { f.Status, f.ObserverId, f.Version })
                .FirstOrDefaultAsync(ct)
                ?? throw new TrackingException("This form was deleted. Reload the page.");
            // The page loaded the form before someone else saved it: theirs would be lost.
            if (savedForm.Version != form.Version)
            {
                throw new TrackingException(FormChangedElsewhere);
            }
            wasSubmitted = savedForm.Status == FormStatus.Submitted;
            if (wasSubmitted && status != FormStatus.Submitted)
            {
                throw new TrackingException("This form has been submitted, so it can't go back to being a draft. Use Save changes instead.");
            }
            if (wasSubmitted && !await IsAdminAsync() && savedForm.ObserverId != (await currentUser.GetAsync()).UserId)
            {
                throw new TrackingException("This form has been submitted. Only the person who wrote it, a GA or the Dept Head can change it.");
            }
            form.ObserverId = savedForm.ObserverId ?? userId;
        }
        else
        {
            form.ObserverId = userId;
        }

        // Changing a submitted form keeps the version it replaces (ObservationFormRevision).
        var replaced = wasSubmitted ? await SavedSnapshotAsync(db, form.Id, ct) : null;

        // The form comes back from the page detached, so the observation is loaded without it.
        var observation = observationId is int id
            ? await db.Observations.FirstOrDefaultAsync(o => o.ObservationId == id && o.TutorId == tutorId, ct)
            : null;

        if (observation is null)
        {
            var semesterId = await CurrentSemesterIdAsync(ct) ?? throw new TrackingException(SemesterService.NoSemesterYet);
            observation = new Observation
            {
                TutorId = tutorId,
                SemesterId = semesterId,
                ProgramAssistantId = observerProgramAssistantId,
                ScheduledDate = form.ObservedAt,
                AppointmentType = dropIn ? AppointmentType.DropIn : null,
                Status = ObservationStatus.Scheduled,
            };
            db.Observations.Add(observation);
        }

        observation.MeetingType = meetingType ?? observation.MeetingType;

        if (status == FormStatus.Submitted)
        {
            observation.Status = ObservationStatus.Completed;
            observation.CompletedDate = form.ObservedAt!.Value.Date;
            observation.ObservationNumber ??= await ObservationNumbering.NextAsync(db, tutorId, observation.SemesterId, ct);
        }

        form.Status = status;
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
        // Update keeps the loaded value as the original, so the save also checks it is still the
        // saved one: that catches a save that lands between the check above and this one.
        form.Version = Guid.NewGuid();

        // Keep the version this change replaces, unless nothing actually changed.
        IReadOnlyList<string>? changedFields = null;
        if (replaced is not null)
        {
            changedFields = replaced.ChangedFields(FormSnapshot.Of(form, observation.MeetingType));
            if (changedFields.Count > 0)
            {
                var actor = await currentUser.GetAsync();
                db.ObservationFormRevisions.Add(new ObservationFormRevision
                {
                    ObservationFormId = form.Id,
                    ReplacedAt = clock.GetLocalNow().DateTime,
                    ReplacedByUserId = actor.UserId,
                    ReplacedByName = actor.UserName,
                    Snapshot = replaced.ToJson(),
                });
            }
        }

        var isNew = observation.ObservationId == 0;
        var entry = await audit.AddAsync(db, new AuditRecord(action,
            wasSubmitted
                ? changedFields is { Count: 0 }
                    ? $"Saved the submitted form for {tutorName} with no changes (Observation {observation.ObservationNumber})"
                    : $"Changed the submitted form for {tutorName}, observed {form.ObservedAt:ddd d MMM h:mm tt} (Observation {observation.ObservationNumber}): {string.Join(", ", changedFields!)}"
                : status == FormStatus.Submitted
                ? $"Submitted the form for {tutorName}, observed {form.ObservedAt:ddd d MMM h:mm tt} (Observation {observation.ObservationNumber})"
                : $"Saved a draft form for {tutorName}" + (isNew ? " (new observation)" : ""),
            EntityType: nameof(Observation), EntityId: isNew ? null : observation.ObservationId.ToString(),
            Details: new
            {
                Number = observation.ObservationNumber, form.ObserverName, form.Location,
                NewObservation = isNew ? true : (bool?)null, ChangedAfterSubmit = wasSubmitted ? true : (bool?)null,
                ChangedFields = changedFields is { Count: > 0 } ? changedFields : null, // names only, never the text
            }));

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // The page keeps its copy of the form, so put back what a retry has to match.
            (form.Version, form.Status) = (pageVersion, pageStatus);
            throw ex switch
            {
                // Someone saved this form between the check above and this save.
                DbUpdateConcurrencyException => new TrackingException(FormChangedElsewhere),
                // The unique (tutor, semester, number) index: someone completed one for this tutor at the same moment.
                _ when status == FormStatus.Submitted =>
                    new TrackingException("Someone else just completed an observation for this tutor. Save again."),
                // A draft: the one-form-per-observation index (two people started this form at once), or
                // the observation was deleted meanwhile.
                _ => new TrackingException("The form couldn't be saved: someone else saved this observation at the same moment. "
                    + "Your text is still on this page. Copy anything you need, reload the page, and save again."),
            };
        }

        if (isNew)
        {
            await AuditLog.SetEntityIdAsync(db, entry, observation.ObservationId, ct);
        }
        return new SavedForm(observation.ObservationId, observation.ObservationNumber);
    }

    // The form as it is saved now, read fresh (not the page's copy).
    private static async Task<FormSnapshot> SavedSnapshotAsync(ApplicationDbContext db, int formId, CancellationToken ct)
    {
        var saved = await db.ObservationForms.AsNoTracking()
            .Include(f => f.Scores)
            .Include(f => f.Tasks)
            .Include(f => f.Observation)
            .FirstAsync(f => f.Id == formId, ct);
        return FormSnapshot.Of(saved, saved.Observation.MeetingType);
    }

    // The earlier versions of an observation's form, newest first, each with the fields the change
    // after it altered. Empty for a form that was never changed after it was submitted.
    public async Task<List<FormRevisionView>> ListFormRevisionsAsync(int observationId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var formId = await db.ObservationForms.AsNoTracking()
            .Where(f => f.ObservationId == observationId)
            .Select(f => (int?)f.Id)
            .FirstOrDefaultAsync(ct);
        if (formId is not { } id)
        {
            return [];
        }

        var revisions = await db.ObservationFormRevisions.AsNoTracking()
            .Where(r => r.ObservationFormId == id)
            .OrderBy(r => r.ReplacedAt).ThenBy(r => r.Id)
            .ToListAsync(ct);
        if (revisions.Count == 0)
        {
            return [];
        }

        var snapshots = revisions.Select(r => FormSnapshot.FromJson(r.Snapshot)).ToList();
        var current = await SavedSnapshotAsync(db, id, ct);
        return revisions
            .Select((r, i) => new FormRevisionView(r.Id, r.ReplacedAt, r.ReplacedByName, snapshots[i],
                snapshots[i].ChangedFields(i + 1 < snapshots.Count ? snapshots[i + 1] : current)))
            .Reverse()
            .ToList();
    }

    private const string FormChangedElsewhere =
        "Someone else saved this form while you had it open, so your changes weren't saved. Your text is still on this page: "
        + "copy what you need, reload the page to see their version, and make your changes again.";

    // ---- Helpers ---------------------------------------------------------------------------

    private async Task<int?> CurrentSemesterIdAsync(CancellationToken ct) =>
        (await semesters.CurrentAsync(ct))?.SemesterId;

    // Observ 1 / Observ 2 create observations, which need a semester. Checked before anything is saved.
    private async Task RefuseDatesWithoutSemesterAsync(TutorRow row, CancellationToken ct)
    {
        if ((row.Observ1 ?? row.Observ2) is not null && await CurrentSemesterIdAsync(ct) is null)
        {
            throw new TrackingException(SemesterService.NoSemesterYet);
        }
    }

    // The page hides these actions from PAs; this stops a request that gets here anyway.
    private async Task RequireAdminAsync(string doing)
    {
        if (!await IsAdminAsync())
        {
            throw new TrackingException($"Only Graduate Assistants and the Department Head can {doing}.");
        }
    }

    // GAs and the Dept Head: they manage tutors and may correct anyone's submitted form.
    private async Task<bool> IsAdminAsync() =>
        (await currentUser.GetAsync()).Role is Roles.GraduateAssistant or Roles.DepartmentHead;

    // A TrackingException is a refusal with the reason the page shows: recorded, then passed on.
    private async Task AuditedAsync(string action, string what, int? entityId, Func<Task> work, string entityType = nameof(Tutor))
    {
        try
        {
            await work();
        }
        catch (TrackingException ex)
        {
            await audit.RecordAsync(new AuditRecord(action, $"{what}: {ex.Message}", AuditOutcome.Refused,
                entityType, entityId is > 0 ? entityId.ToString() : null));
            throw;
        }
    }

    // Observ 1 and Observ 2 as the grid shows them now, before an edit changes them.
    private async Task<(DateTime? Observ1, DateTime? Observ2)> CompletedDatesAsync(ApplicationDbContext db, int tutorId, CancellationToken ct)
    {
        var semesterId = await CurrentSemesterIdAsync(ct);
        var completed = await db.Observations.AsNoTracking()
            .Where(o => o.TutorId == tutorId && o.SemesterId == semesterId && o.Status == ObservationStatus.Completed)
            .Select(o => new { o.ObservationNumber, o.CompletedDate })
            .ToListAsync(ct);
        return (completed.FirstOrDefault(o => o.ObservationNumber == 1)?.CompletedDate,
                completed.FirstOrDefault(o => o.ObservationNumber == 2)?.CompletedDate);
    }

    private static string NameOf(TutorRow row) =>
        string.IsNullOrWhiteSpace(row.LastName) ? $"Tutor {row.User}".Trim() : row.TutorName.Trim();

    private static string StatusName(string? status) => status switch
    {
        ObservationRules.StatusNew => "New",
        ObservationRules.StatusPa => "PA",
        null => "Returning",
        _ => status,
    };

    private static string? Day(DateTime? date) => date?.ToString("M/d/yyyy");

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
