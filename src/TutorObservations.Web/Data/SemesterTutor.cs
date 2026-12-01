using Microsoft.EntityFrameworkCore;

namespace TutorObservations.Web.Data;

// One tutor on one semester's roster. The tutor grid, Statistics, Observe Now and the reports count
// only the tutors on the semester's roster, so a tutor who leaves drops off the next semester and
// keeps every observation and form from the semesters they worked.
public class SemesterTutor
{
    public int SemesterId { get; set; }
    public Semester Semester { get; set; } = null!;

    public int TutorId { get; set; }
    public Tutor Tutor { get; set; } = null!;
}

// Who is on a semester's roster, and the writes that change it.
//
// A semester from before rosters existed has no roster rows at all, and counts every tutor, as it
// always did. The first change to such a roster saves that full list first (EnsureSavedAsync), so
// taking one tutor off never empties it; starting the next semester saves it as well.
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

    // A new semester starts with the roster of the one before it (the latest that starts earlier), or
    // with every tutor when there is none. If the one before has no roster rows, the tutors it counts
    // today are saved onto it too, so tutors added from now on don't appear in it.
    // Returns how many tutors the new semester starts with, PAs not counted (the number the Semesters
    // page and Statistics show). The caller saves.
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
