using Microsoft.EntityFrameworkCore;

namespace TutorObservations.Web.Data;

// Numbers are given on completion (highest that semester + 1) and kept. Open bookings have none,
// so a cancelled one never leaves a gap.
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
