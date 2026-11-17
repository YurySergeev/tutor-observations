using Microsoft.EntityFrameworkCore;

namespace TutorObservations.Web.Data.Tracking;

public sealed record TutorMatch(int TutorId, string FirstName, string LastName, string User, string? Status);

// Looks tutors up by name or Kent username for the top-bar search box.
public sealed class TutorSearchService(IDbContextFactory<ApplicationDbContext> dbFactory)
{
    public async Task<List<TutorMatch>> SearchAsync(string? text, int max = 8, CancellationToken ct = default)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length < 2) return [];

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Tutors.AsNoTracking()
            .Where(t => t.FirstName.Contains(text) || t.LastName.Contains(text)
                     || t.User.Contains(text)
                     || (t.FirstName + " " + t.LastName).Contains(text))
            .OrderBy(t => t.LastName).ThenBy(t => t.FirstName)
            .Take(max)
            .Select(t => new TutorMatch(t.TutorId, t.FirstName, t.LastName, t.User, t.Status))
            .ToListAsync(ct);
    }
}
