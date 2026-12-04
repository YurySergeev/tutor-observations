using Microsoft.EntityFrameworkCore;

namespace TutorObservations.Web.Data;

// One tutor on one semester's roster. Everything counts only rostered tutors, so someone who leaves
// drops off the next semester but keeps their history.
public class SemesterTutor
{
    public int SemesterId { get; set; }
    public Semester Semester { get; set; } = null!;

    public int TutorId { get; set; }
    public Tutor Tutor { get; set; } = null!;
}

// Roster reads and writes. Old semesters with no roster rows count every tutor; the first change
// saves that full list first (EnsureSavedAsync), so taking one off never empties it.
public static class SemesterRoster
{
    // Tutors on the semester's roster. With no semester at all (none set up yet), every tutor.
    public static IQueryable<Tutor> TutorsOn(ApplicationDbContext db, int? semesterId)
    {
        if (semesterId is not { } id)
        {
            return db.Tutors;
        }
        return db.Tutors.Where(t =>
            db.SemesterTutors.Any(r => r.SemesterId == id && r.TutorId == t.TutorId)
            || !db.SemesterTutors.Any(r => r.SemesterId == id));
    }

    public static async Task<bool> IsOnAsync(ApplicationDbContext db, int? semesterId, int tutorId, CancellationToken ct = default) =>
        await TutorsOn(db, semesterId).AnyAsync(t => t.TutorId == tutorId, ct);

    // For deciding many (semester, tutor) pairs at once, as TutorsOn would, with two queries.
    public static async Task<Func<int?, int, bool>> CheckerAsync(ApplicationDbContext db, IReadOnlyCollection<int> tutorIds,
        CancellationToken ct = default)
    {
        var pairs = (await db.SemesterTutors.Where(r => tutorIds.Contains(r.TutorId))
                .Select(r => new { r.SemesterId, r.TutorId }).ToListAsync(ct))
            .Select(r => (r.SemesterId, r.TutorId)).ToHashSet();
        var withRows = (await db.SemesterTutors.Select(r => r.SemesterId).Distinct().ToListAsync(ct)).ToHashSet();
        return (semesterId, tutorId) => semesterId is not { } id || !withRows.Contains(id) || pairs.Contains((id, tutorId));
    }

    // Saves every tutor onto a roster that has no rows yet, so the change that follows starts from
    // the list the semester was already counting. Does nothing to a roster that has rows.
    public static async Task EnsureSavedAsync(ApplicationDbContext db, int semesterId, CancellationToken ct = default)
    {
        if (await db.SemesterTutors.AnyAsync(r => r.SemesterId == semesterId, ct))
        {
            return;
        }
        var everyone = await db.Tutors.Select(t => t.TutorId).ToListAsync(ct);
        db.SemesterTutors.AddRange(everyone.Select(id => new SemesterTutor { SemesterId = semesterId, TutorId = id }));
        await db.SaveChangesAsync(ct);
    }

    // A new semester copies the previous roster, or every tutor if there is none. A previous semester
    // with no rows gets its current list saved, so tutors added later don't show up in it.
    // Returns the tutor count without PAs. The caller saves.
    public static async Task<int> CopyFromPreviousAsync(ApplicationDbContext db, Semester semester, CancellationToken ct = default)
    {
        var previousId = await db.Semesters
            .Where(s => s.StartDate < semester.StartDate && s.SemesterId != semester.SemesterId)
            .OrderByDescending(s => s.StartDate)
            .Select(s => (int?)s.SemesterId)
            .FirstOrDefaultAsync(ct);

        var tutors = previousId is null
            ? []
            : await db.SemesterTutors.Where(r => r.SemesterId == previousId)
                .Select(r => new { r.TutorId, r.Tutor.Status }).ToListAsync(ct);
        if (tutors.Count == 0)
        {
            tutors = await db.Tutors.Select(t => new { t.TutorId, t.Status }).ToListAsync(ct);
            if (previousId is { } id)
            {
                db.SemesterTutors.AddRange(tutors.Select(t => new SemesterTutor { SemesterId = id, TutorId = t.TutorId }));
            }
        }

        db.SemesterTutors.AddRange(tutors.Select(t => new SemesterTutor { Semester = semester, TutorId = t.TutorId }));
        return tutors.Count(t => t.Status != Tracking.ObservationRules.StatusPa);
    }
}
