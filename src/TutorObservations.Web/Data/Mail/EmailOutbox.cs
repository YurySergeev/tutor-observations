using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TutorObservations.Web.Data.Audit;

namespace TutorObservations.Web.Data.Mail;

// Wakes the sender when an email is queued, so it never polls the database while idle (the free
// Azure SQL database pauses when nobody uses it, and polling would keep it awake).
public sealed class OutboxSignal
{
    private readonly SemaphoreSlim signal = new(0, 1);

    public void Wake()
    {
        try
        {
            signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already woken.
        }
    }

    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct) => signal.WaitAsync(timeout, ct);
}

// Emails waiting to go: how many, and roughly when the last will have gone. LastExpectedAt is UTC.
public sealed record OutboxBacklog(int Pending, int PerHour, DateTime? LastExpectedAt)
{
    // For the Users pages. Pass the app's zone (clock.LocalTimeZone), not the machine's.
    public string Describe(TimeZoneInfo zone)
    {
        var waiting = Pending == 1 ? "1 email is waiting to be sent." : $"{Pending} emails are waiting to be sent.";
        var when = LastExpectedAt is { } last
            ? $" At most {PerHour} go out an hour: if the site stays in use, the last should go at about {TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(last, DateTimeKind.Utc), zone):h:mm tt}."
            : "";
        return waiting + when + " Emails only go out while the site is running; it starts again whenever someone opens it.";
    }
}

// Puts emails in the outbox and reports on them. EmailOutboxProcessor sends them.
public sealed class EmailOutbox(
    IDbContextFactory<ApplicationDbContext> factory,
    TimeProvider clock,
    OutboxSignal signal,
    EmailFeature feature,
    ICurrentUser currentUser,
    IOptions<EmailOptions> options)
{
    public bool On => feature.On;

    // Returns false, and queues nothing, when the user already has an email waiting: both kinds
    // deliver a set-password link, so a second one would only be a duplicate. The check below
    // catches the usual case; the database's one-pending-email-per-user index catches two requests
    // that both pass it at once, and the loser of that race returns false too.
    public async Task<bool> QueueAsync(ApplicationUser user, OutboxEmailKind kind, CancellationToken ct = default)
    {
        if (!On)
        {
            throw new InvalidOperationException("Email is off: set Email:Provider (see the README).");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var actor = await currentUser.GetAsync();
        await using var db = await factory.CreateDbContextAsync(ct);
        if (await HasPendingAsync(db, user.Id, ct))
        {
            return false;
        }
        db.OutboxEmails.Add(new OutboxEmail
        {
            Kind = kind,
            Status = OutboxEmailStatus.Pending,
            UserId = user.Id,
            ToAddress = user.Email ?? "",
            RequestedBy = actor.UserName,
            CreatedAt = now,
            NextAttemptAt = now,
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The failed row is still tracked by db, so look again through a fresh context. If the
            // other request's email is there, it already woke the sender; otherwise it was
            // something else, and the caller should hear about it.
            await using var fresh = await factory.CreateDbContextAsync(ct);
            if (await HasPendingAsync(fresh, user.Id, ct))
            {
                return false;
            }
            throw;
        }
        signal.Wake();
        return true;
    }

    private static Task<bool> HasPendingAsync(ApplicationDbContext db, string userId, CancellationToken ct) =>
        db.OutboxEmails.AsNoTracking().AnyAsync(e => e.UserId == userId && e.Status == OutboxEmailStatus.Pending, ct);

    // The newest email for each account, for the Users page. The table stays small (a few per
    // account), so this reads it whole rather than asking SQL for a per-group newest row.
    public async Task<Dictionary<string, OutboxEmail>> LatestByUserAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.OutboxEmails.AsNoTracking().OrderByDescending(e => e.OutboxEmailId).ToListAsync(ct);
        return rows.GroupBy(e => e.UserId).ToDictionary(g => g.Key, g => g.First());
    }

    public async Task<OutboxBacklog> BacklogAsync(CancellationToken ct = default)
    {
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var hourAgo = now.AddHours(-1);
        await using var db = await factory.CreateDbContextAsync(ct);
        var pending = await db.OutboxEmails.CountAsync(e => e.Status == OutboxEmailStatus.Pending, ct);
        if (pending == 0)
        {
            return new OutboxBacklog(0, o.MaxPerHour, null);
        }

        var recent = await db.OutboxEmails
            .Where(e => e.LastAttemptAt > hourAgo)
            .Select(e => e.LastAttemptAt!.Value)
            .ToListAsync(ct);
        return new OutboxBacklog(pending, o.MaxPerHour,
            SendingLimits.LastOf(pending, recent, now, o.MaxPerMinute, o.MaxPerHour));
    }
}
