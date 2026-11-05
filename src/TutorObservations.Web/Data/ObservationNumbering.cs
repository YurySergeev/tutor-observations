using Microsoft.EntityFrameworkCore;

namespace TutorObservations.Web.Data;

// The one numbering rule: an observation gets its number when it is completed, the tutor's highest
// number in that semester + 1, and keeps it. Open bookings (claims, drafts, workbook rows with no
// outcome) have no number, so a booking that is cancelled never leaves a gap (1, 3).
public static class ObservationNumbering
{
    public static async Task<int> NextAsync(ApplicationDbContext db, int tutorId, int? semesterId, CancellationToken ct = default)
    {
        var highest = await db.Observations
            .Where(o => o.TutorId == tutorId && o.SemesterId == semesterId && o.ObservationNumber != null)
            .MaxAsync(o => o.ObservationNumber, ct);
        return (highest ?? 0) + 1;
    }
}
