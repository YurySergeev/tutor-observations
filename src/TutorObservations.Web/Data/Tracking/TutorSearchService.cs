using Microsoft.EntityFrameworkCore;

namespace TutorObservations.Web.Data.Tracking;

public sealed record TutorMatch(int TutorId, string FirstName, string LastName, string User, string? Status);

// Looks tutors up by name or Kent username for the top-bar search box. Matching is
// ObservationRules.Search, the same as the lookup on Statistics, so both find the same people. The
// roster is a few hundred rows at most, so it is matched in memory, which also makes it
// case-insensitive on every database.
public sealed class TutorSearchService(IDbContextFactory<ApplicationDbContext> dbFactory)
{
    public const int MinimumLength = 2;

    public async Task<List<TutorMatch>> SearchAsync(string? text, int max = 8, CancellationToken ct = default)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length < MinimumLength) return [];

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var roster = await db.Tutors.AsNoTracking()
            .Select(t => new TutorRow { Id = t.TutorId, LastName = t.LastName, FirstName = t.FirstName, User = t.User, Status = t.Status })
            .ToListAsync(ct);

        return ObservationRules.Search(text, roster)
            .OrderBy(t => t.LastName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.FirstName, StringComparer.OrdinalIgnoreCase)
            .Take(max)
            .Select(t => new TutorMatch(t.Id, t.FirstName, t.LastName, t.User, t.Status))
            .ToList();
    }
}
