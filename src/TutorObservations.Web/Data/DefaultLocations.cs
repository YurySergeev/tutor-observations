using Microsoft.EntityFrameworkCore;

namespace TutorObservations.Web.Data;

// Locations every site should have, so the Statistics location filter lists them before anyone has
// typed them on a form. Runs at every start (DbInitializer), on every site, live included.
public static class DefaultLocations
{
    public static readonly IReadOnlyList<string> Names = ["Tri Towers", "Eastway"];

    // Adds each default name that no saved location already covers, and returns what it added.
    // "Covers" ignores case, spaces and punctuation, and allows more after it: a site that already has
    // "Tri-Towers" or "Eastway 102" gets no second, near-identical location.
    public static async Task<IReadOnlyList<string>> AddMissingAsync(ApplicationDbContext db, CancellationToken ct = default)
    {
        var saved = (await db.Locations.Select(l => l.Name).ToListAsync(ct)).Select(Key).ToList();
        var added = Names.Where(name => !saved.Any(s => s.Contains(Key(name), StringComparison.Ordinal))).ToList();
        if (added.Count == 0)
        {
            return added;
        }

        db.Locations.AddRange(added.Select(name => new Location { Name = name }));
        await db.SaveChangesAsync(ct);
        return added;
    }

    private static string Key(string name) =>
        new string(name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
}
