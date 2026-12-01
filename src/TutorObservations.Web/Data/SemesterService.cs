using Microsoft.EntityFrameworkCore;
using TutorObservations.Web.Data.Audit;

namespace TutorObservations.Web.Data;

// TutorsMadeReturning is only set by StartNewSemesterAsync. TutorsOnRoster is how many tutors (PAs
// not counted) a new semester starts with, carried over from the semester before it.
public sealed record SemesterResult(bool Success, string? Error, int? SemesterId = null, int TutorsMadeReturning = 0, int TutorsOnRoster = 0)
{
    public static SemesterResult Fail(string error) => new(false, error);
}

// One semester as the Semesters page lists it. TutorCount is the tutors on its roster, PAs left out,
// the same total Statistics shows for it.
public sealed record SemesterRow(
    int SemesterId,
    string Name,
    DateTime StartDate,
    DateTime EndDate,
    bool IsCurrent,
    int ObservationCount,
    int TutorCount);

// The one place that decides which semester is current, and the only thing that writes semesters
// from the web app. (The workbook import still creates its own semester.)
public sealed class SemesterService(IDbContextFactory<ApplicationDbContext> factory, TimeProvider clock, AuditLog audit)
{
    // Why a claim, a new form or a grid date is refused before any semester exists: an observation
    // with no semester counts nowhere and slips past the one-Observation-1-per-semester index.
    public const string NoSemesterYet = "There is no semester yet. A GA or the Dept Head needs to add one on the Semesters page first.";

    private DateTime Today => clock.GetLocalNow().Date;

    // The semester containing the date; otherwise the most recent one that started before it;
    // otherwise the latest. Pure, so callers that already hold the list can resolve many dates.
    public static Semester? ForDate(IEnumerable<Semester> semesters, DateTime date)
    {
        var newestFirst = semesters.OrderByDescending(s => s.StartDate).ToList();
        return newestFirst.FirstOrDefault(s => s.StartDate <= date && date <= s.EndDate)
               ?? newestFirst.FirstOrDefault(s => s.StartDate <= date)
               ?? newestFirst.FirstOrDefault();
    }

    public Task<Semester?> CurrentAsync(CancellationToken ct = default) => ForDateAsync(Today, ct);

    public async Task<Semester?> ForDateAsync(DateTime date, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return ForDate(await db.Semesters.AsNoTracking().ToListAsync(ct), date);
    }

    public async Task<List<Semester>> AllAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Semesters.AsNoTracking().ToListAsync(ct);
    }

    // Newest first, with the current one marked.
    public async Task<List<SemesterRow>> ListAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var semesters = await db.Semesters.AsNoTracking().ToListAsync(ct);
        var currentId = ForDate(semesters, Today)?.SemesterId;

        var counts = await db.Observations.AsNoTracking()
            .Where(o => o.SemesterId != null)
            .GroupBy(o => o.SemesterId!.Value)
            .Select(g => new { SemesterId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.SemesterId, x => x.Count, ct);

        // A semester with no roster rows counts every tutor (SemesterRoster).
        var withRoster = (await db.SemesterTutors.Select(r => r.SemesterId).Distinct().ToListAsync(ct)).ToHashSet();
        var rosterTutors = await db.SemesterTutors.AsNoTracking()
            .Where(r => r.Tutor.Status == null || r.Tutor.Status != Tracking.ObservationRules.StatusPa)
            .GroupBy(r => r.SemesterId)
            .Select(g => new { SemesterId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.SemesterId, x => x.Count, ct);
        var everyTutor = await db.Tutors.CountAsync(t => t.Status == null || t.Status != Tracking.ObservationRules.StatusPa, ct);

        return semesters
            .OrderByDescending(s => s.StartDate)
            .Select(s => new SemesterRow(s.SemesterId, s.Name, s.StartDate, s.EndDate,
                s.SemesterId == currentId, counts.GetValueOrDefault(s.SemesterId),
                withRoster.Contains(s.SemesterId) ? rosterTutors.GetValueOrDefault(s.SemesterId) : everyTutor))
            .ToList();
    }

    // How many tutors StartNewSemesterAsync would turn from New into Returning.
    public async Task<int> NewTutorCountAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Tutors.CountAsync(t => t.Status == Tracking.ObservationRules.StatusNew, ct);
    }

    public async Task<SemesterResult> CreateAsync(string name, DateTime start, DateTime end, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var error = await ValidateAsync(db, null, name, start, end, ct);
        if (error is not null)
        {
            return await RefuseAsync(AuditActions.SemesterCreate, name, error, null);
        }

        var semester = New(name, start, end);
        db.Semesters.Add(semester);
        var onRoster = await SemesterRoster.CopyFromPreviousAsync(db, semester, ct);
        var entry = await audit.AddAsync(db, new AuditRecord(AuditActions.SemesterCreate,
            $"Created {semester.Name} ({Dates(semester.StartDate, semester.EndDate)}) with {Tutors(onRoster)} on its roster",
            EntityType: nameof(Semester), Details: new { TutorsOnRoster = onRoster }));

        var result = await SaveAsync(db, semester, ct);
        if (!result.Success)
        {
            return await RefuseAsync(AuditActions.SemesterCreate, name, result.Error!, null);
        }
        await AuditLog.SetEntityIdAsync(db, entry, semester.SemesterId, ct);
        return result with { TutorsOnRoster = onRoster };
    }

    // Changing the dates does not move any observation: each keeps the semester it was recorded in.
    public async Task<SemesterResult> UpdateAsync(int semesterId, string name, DateTime start, DateTime end, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var semester = await db.Semesters.FirstOrDefaultAsync(s => s.SemesterId == semesterId, ct);
        if (semester is null)
        {
            return await RefuseAsync(AuditActions.SemesterEdit, name, "That semester no longer exists.", semesterId);
        }

        var error = await ValidateAsync(db, semesterId, name, start, end, ct);
        if (error is not null)
        {
            return await RefuseAsync(AuditActions.SemesterEdit, semester.Name, error, semesterId);
        }

        var before = new { semester.Name, Start = Day(semester.StartDate), End = Day(semester.EndDate) };
        semester.Name = name.Trim();
        semester.StartDate = start.Date;
        semester.EndDate = end.Date;
        var changes = AuditDetails.Changes(
            ("Name", before.Name, semester.Name),
            ("Start", before.Start, Day(semester.StartDate)),
            ("End", before.End, Day(semester.EndDate)));
        await audit.AddAsync(db, new AuditRecord(AuditActions.SemesterEdit,
            changes is null ? $"Saved {semester.Name} with no changes" : $"Edited {before.Name}: {string.Join(", ", changes.Keys)}",
            EntityType: nameof(Semester), EntityId: semesterId.ToString(), Details: changes));

        var result = await SaveAsync(db, semester, ct);
        return result.Success ? result : await RefuseAsync(AuditActions.SemesterEdit, before.Name, result.Error!, semesterId);
    }

    // Creates the semester and turns every New tutor into a Returning one, together or not at all.
    // PAs and returning tutors are untouched. Nothing is deleted: earlier observations keep their
    // own SemesterId, so every count that is scoped to a semester starts again from zero.
    public async Task<SemesterResult> StartNewSemesterAsync(string name, DateTime start, DateTime end, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var error = await ValidateAsync(db, null, name, start, end, ct);
        if (error is not null)
        {
            return await RefuseAsync(AuditActions.SemesterStartNew, name, error, null);
        }

        // SQL Server's retrying execution strategy refuses a transaction the app opens itself
        // unless the whole unit runs inside the strategy.
        var strategy = db.Database.CreateExecutionStrategy();
        try
        {
            return await strategy.ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                var version = Guid.NewGuid();
                var madeReturning = await db.Tutors
                    .Where(t => t.Status == Tracking.ObservationRules.StatusNew)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(t => t.Status, (string?)null)
                        .SetProperty(t => t.Version, version), ct); // an open grid row still saying New can't undo this

                var semester = New(name, start, end);
                db.Semesters.Add(semester);
                var onRoster = await SemesterRoster.CopyFromPreviousAsync(db, semester, ct);
                var entry = await audit.AddAsync(db, new AuditRecord(AuditActions.SemesterStartNew,
                    $"Started {semester.Name} ({Dates(semester.StartDate, semester.EndDate)}) with {Tutors(onRoster)} on its roster; "
                    + $"{madeReturning} new {(madeReturning == 1 ? "tutor is" : "tutors are")} now returning",
                    EntityType: nameof(Semester), Details: new { TutorsMadeReturning = madeReturning, TutorsOnRoster = onRoster }));
                await db.SaveChangesAsync(ct);
                await AuditLog.SetEntityIdAsync(db, entry, semester.SemesterId, ct);

                await transaction.CommitAsync(ct);
                return new SemesterResult(true, null, semester.SemesterId, madeReturning, onRoster);
            });
        }
        catch (DbUpdateException)
        {
            return await RefuseAsync(AuditActions.SemesterStartNew, name,
                "Another semester with that name was just added. Choose a different name.", null);
        }
    }

    private async Task<SemesterResult> RefuseAsync(string action, string? name, string reason, int? semesterId)
    {
        var what = string.IsNullOrWhiteSpace(name) ? "Semester" : name.Trim();
        await audit.RecordAsync(new AuditRecord(action, $"{what}: {reason}", AuditOutcome.Refused,
            nameof(Semester), semesterId?.ToString()));
        return SemesterResult.Fail(reason);
    }

    private static string Day(DateTime date) => date.ToString("M/d/yyyy");

    private static string Dates(DateTime start, DateTime end) => $"{Day(start)} to {Day(end)}";

    private static string Tutors(int count) => count == 1 ? "1 tutor" : $"{count} tutors";

    private static Semester New(string name, DateTime start, DateTime end) => new()
    {
        Name = name.Trim(),
        StartDate = start.Date,
        EndDate = end.Date,
    };

    private static async Task<SemesterResult> SaveAsync(ApplicationDbContext db, Semester semester, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The unique index on Name: someone added the same name at the same moment.
            return SemesterResult.Fail("Another semester with that name was just added. Choose a different name.");
        }
        return new SemesterResult(true, null, semester.SemesterId);
    }

    private static async Task<string?> ValidateAsync(
        ApplicationDbContext db, int? exceptId, string name, DateTime start, DateTime end, CancellationToken ct)
    {
        var trimmed = name?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            return "Enter a name, for example \"Spring 2027\".";
        }
        if (trimmed.Length > 50)
        {
            return "The name can be at most 50 characters.";
        }
        if (end.Date <= start.Date)
        {
            return "The end date must be after the start date.";
        }

        var others = await db.Semesters.AsNoTracking()
            .Where(s => s.SemesterId != exceptId)
            .ToListAsync(ct);

        if (others.Any(s => string.Equals(s.Name.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            return $"There is already a semester called {trimmed}.";
        }

        // Both ends are inclusive days, so a semester may start the day after another ends.
        var overlap = others.FirstOrDefault(s => s.StartDate <= end.Date && start.Date <= s.EndDate);
        if (overlap is not null)
        {
            return $"Those dates overlap {overlap.Name} ({overlap.StartDate:M/d/yyyy} to {overlap.EndDate:M/d/yyyy}).";
        }

        return null;
    }
}
