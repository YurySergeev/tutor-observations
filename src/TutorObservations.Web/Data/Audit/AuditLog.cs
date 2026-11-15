using Microsoft.EntityFrameworkCore;

namespace TutorObservations.Web.Data.Audit;

// What a caller says about an action. The log adds who, when and (for account events) from where.
public sealed record AuditRecord(
    string Action,
    string Summary,
    AuditOutcome Outcome = AuditOutcome.Succeeded,
    string? EntityType = null,
    string? EntityId = null,
    object? Details = null);

// Filters for the Activity page. From and To are local dates, both included.
public sealed record AuditQuery(
    string? UserName = null,
    string? Area = null,
    string? Action = null,
    AuditOutcome? Outcome = null,
    DateTime? From = null,
    DateTime? To = null,
    string? Text = null,
    string? EntityType = null,
    string? EntityId = null,
    int Page = 1,
    int PageSize = AuditLog.DefaultPageSize);

public sealed record AuditPage(IReadOnlyList<AuditEntry> Items, int Total, int Page, int PageSize)
{
    public int PageCount => Total == 0 ? 1 : (Total + PageSize - 1) / PageSize;
}

// The one way into the audit table. It only adds and searches: nothing in the app edits or deletes
// an entry.
//
// A change to data adds its entry to the same DbContext as the change (AddAsync), so the two are
// saved together: never a change without its entry, never an entry for a change that failed.
// Things with no data change of their own (a sign-in, a download, a refusal) are written on their
// own (RecordAsync).
public sealed class AuditLog(IDbContextFactory<ApplicationDbContext> factory, TimeProvider clock, ICurrentUser currentUser)
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 200;

    private const int SummaryLength = 500;

    // Adds the entry to the caller's context without saving it. The caller's SaveChanges stores both.
    // Returned so that a new row's key, known only after that save, can be filled in (SetEntityIdAsync).
    public async Task<AuditEntry> AddAsync(ApplicationDbContext db, AuditRecord record, AuditActor? actor = null)
    {
        var who = actor ?? await currentUser.GetAsync();
        var entry = Build(record, who, currentUser.IpAddress);
        db.AuditEntries.Add(entry);
        return entry;
    }

    // For an action that creates a row: its key exists only once the change is saved, so the entry
    // saved with it gets the key straight afterwards, from the same context. Nothing else changes.
    public static async Task SetEntityIdAsync(ApplicationDbContext db, AuditEntry entry, object id, CancellationToken ct = default)
    {
        entry.EntityId = id.ToString();
        await db.SaveChangesAsync(ct);
    }

    // Writes the entry straight away, in a context of its own.
    public async Task RecordAsync(AuditRecord record, AuditActor? actor = null, CancellationToken ct = default)
    {
        var who = actor ?? await currentUser.GetAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        db.AuditEntries.Add(Build(record, who, currentUser.IpAddress));
        await db.SaveChangesAsync(ct);
    }

    private AuditEntry Build(AuditRecord record, AuditActor actor, string? ipAddress)
    {
        if (!AuditActions.IsKnown(record.Action))
        {
            throw new ArgumentException($"'{record.Action}' is not in AuditActions.", nameof(record));
        }

        var summary = record.Summary.Trim();
        if (summary.Length > SummaryLength)
        {
            summary = summary[..(SummaryLength - 1)] + "…";
        }

        return new AuditEntry
        {
            OccurredAt = clock.GetUtcNow().UtcDateTime,
            UserId = actor.UserId,
            UserName = actor.UserName,
            Role = actor.Role,
            Action = record.Action,
            Outcome = record.Outcome,
            EntityType = record.EntityType,
            EntityId = record.EntityId,
            Summary = summary,
            Details = AuditDetails.Serialize(record.Details),
            // Where someone signed in from is worth keeping; where they claimed an appointment from is not.
            IpAddress = AuditActions.IsAccountAction(record.Action) ? ipAddress : null,
        };
    }

    // Newest first.
    public async Task<AuditPage> SearchAsync(AuditQuery query, CancellationToken ct = default)
    {
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);
        var page = Math.Max(1, query.Page);

        await using var db = await factory.CreateDbContextAsync(ct);
        var entries = db.AuditEntries.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.UserName))
        {
            entries = entries.Where(e => e.UserName == query.UserName);
        }
        if (!string.IsNullOrWhiteSpace(query.Action))
        {
            entries = entries.Where(e => e.Action == query.Action);
        }
        else if (!string.IsNullOrWhiteSpace(query.Area))
        {
            var codes = AuditActions.InArea(query.Area).ToList();
            entries = entries.Where(e => codes.Contains(e.Action));
        }
        if (query.Outcome is { } outcome)
        {
            entries = entries.Where(e => e.Outcome == outcome);
        }
        if (query.From is { } from)
        {
            var fromUtc = ToUtc(from.Date);
            entries = entries.Where(e => e.OccurredAt >= fromUtc);
        }
        if (query.To is { } to)
        {
            var toUtc = ToUtc(to.Date.AddDays(1));
            entries = entries.Where(e => e.OccurredAt < toUtc);
        }
        if (!string.IsNullOrWhiteSpace(query.EntityType))
        {
            entries = entries.Where(e => e.EntityType == query.EntityType);
        }
        if (!string.IsNullOrWhiteSpace(query.EntityId))
        {
            entries = entries.Where(e => e.EntityId == query.EntityId);
        }
        if (!string.IsNullOrWhiteSpace(query.Text))
        {
            var pattern = "%" + EscapeLike(query.Text.Trim()) + "%";
            entries = entries.Where(e => EF.Functions.Like(e.Summary, pattern, "\\"));
        }

        var total = await entries.CountAsync(ct);
        var items = await entries
            .OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.AuditEntryId)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);

        return new AuditPage(items, total, page, pageSize);
    }

    // The tutor behind each observation id, so the Activity page can link an entry to its form page.
    // Ids that are not numbers, or whose observation was deleted with its tutor, are left out.
    public async Task<Dictionary<string, int>> ObservationTutorsAsync(IEnumerable<string?> observationIds, CancellationToken ct = default)
    {
        var ids = observationIds
            .Select(id => int.TryParse(id, out var n) ? n : (int?)null)
            .OfType<int>().Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Observations.AsNoTracking()
            .Where(o => ids.Contains(o.ObservationId))
            .ToDictionaryAsync(o => o.ObservationId.ToString(), o => o.TutorId, ct);
    }

    // Everyone who appears in the log, for the user filter.
    public async Task<List<string>> ListUserNamesAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.AuditEntries.AsNoTracking()
            .Select(e => e.UserName).Distinct().OrderBy(n => n)
            .ToListAsync(ct);
    }

    // Entries are stored in UTC and shown in the app's local time.
    public DateTime ToLocal(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), clock.LocalTimeZone);

    private DateTime ToUtc(DateTime local) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), clock.LocalTimeZone);

    private static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");
}
