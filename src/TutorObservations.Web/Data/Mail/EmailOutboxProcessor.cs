using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TutorObservations.Web.Data.Accounts;

namespace TutorObservations.Web.Data.Mail;

// Sends what is due in the outbox, oldest first, as fast as the sending limits allow.
// Runs in EmailOutboxWorker; tests call it directly with a fake clock and transport.
// Assumes one running copy of the app (the Container App has max-replicas 1). During a deploy the
// old and new revisions overlap for a few seconds, so an email due at that moment could go twice.
// That is accepted: delivery is at-least-once, and both links work until one is used.
public sealed class EmailOutboxProcessor(
    IDbContextFactory<ApplicationDbContext> factory,
    UserManager<ApplicationUser> users,
    IMailTransport transport,
    TimeProvider clock,
    IOptions<EmailOptions> options,
    IOptions<DataProtectionTokenProviderOptions> tokenOptions,
    ILogger<EmailOutboxProcessor> logger)
{
    // Returns when to call again: the next due time or the next free slot, or null when nothing waits.
    public async Task<DateTime?> ProcessDueAsync(CancellationToken ct = default)
    {
        var o = options.Value;
        await using var db = await factory.CreateDbContextAsync(ct);

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var now = clock.GetUtcNow().UtcDateTime;

            var next = await db.OutboxEmails
                .Where(e => e.Status == OutboxEmailStatus.Pending)
                .OrderBy(e => e.NextAttemptAt).ThenBy(e => e.OutboxEmailId)
                .FirstOrDefaultAsync(ct);
            if (next is null)
            {
                return null;
            }
            if (next.NextAttemptAt > now)
            {
                return DateTime.SpecifyKind(next.NextAttemptAt, DateTimeKind.Utc);
            }

            var hourAgo = now.AddHours(-1);
            var recent = await db.OutboxEmails
                .Where(e => e.LastAttemptAt > hourAgo)
                .Select(e => e.LastAttemptAt!.Value)
                .ToListAsync(ct);
            var slot = SendingLimits.NextSlot(recent, now, o.MaxPerMinute, o.MaxPerHour);
            if (slot > now)
            {
                return slot;
            }

            var throttled = await SendAsync(next, now, o, ct);
            // Not cancellable: a scale-to-zero or deploy cancels ct, the service may already have accepted
            // the email, and the result must be recorded or it would be sent again. One send plus one save
            // fit easily within the 30-second shutdown.
            await db.SaveChangesAsync(CancellationToken.None);
            if (throttled)
            {
                // The limits apply to the whole subscription, so nothing else goes until this one is due.
                return DateTime.SpecifyKind(next.NextAttemptAt, DateTimeKind.Utc);
            }
        }
    }

    // Returns true when the service said to slow down.
    private async Task<bool> SendAsync(OutboxEmail email, DateTime now, EmailOptions o, CancellationToken ct)
    {
        OutgoingEmail message;
        try
        {
            var user = await users.FindByIdAsync(email.UserId);
            if (user?.Email is null)
            {
                // Nothing went to the service, so this does not count against the limits.
                email.Attempts++;
                Fail(email, "The account no longer exists or has no email address.");
                return false;
            }

            // Disabled by an admin (locked until far in the future), as the Users page tests it. Not
            // IsLockedOutAsync: a temporary lockout after wrong passwords is when a link is needed most.
            if (user.LockoutEnd is { } end && end > new DateTimeOffset(now, TimeSpan.Zero).AddYears(50))
            {
                email.Attempts++;
                Fail(email, "The account is disabled");
                return false;
            }

            // Made now, not when queued: the link is never stored, and its lifetime starts when it is sent.
            var link = PasswordLink.Build(new Uri(o.AppBaseUrl), await users.GeneratePasswordResetTokenAsync(user));
            var expiry = PasswordLink.ExpiryText(tokenOptions.Value.TokenLifespan);
            var content = email.Kind == OutboxEmailKind.Invitation
                ? EmailTemplates.Invitation(user.DisplayName, link, expiry)
                : EmailTemplates.PasswordLink(user.DisplayName, link, expiry);

            email.ToAddress = user.Email;
            message = new OutgoingEmail(user.Email, content.Subject, content.Html, content.PlainText);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            // One bad row must not block the queue: treat it as a passing failure, so MaxAttempts retires it.
            var type = ex.GetType().Name;
            logger.LogWarning("Could not prepare {Kind} email {Id}: {Type}", email.Kind, email.OutboxEmailId, type);
            email.Attempts++;
            RetryOrFail(email, now, o, type);
            return false;
        }

        email.Attempts++;
        email.LastAttemptAt = now;
        // Not cancellable, for the same reason as the save in ProcessDueAsync.
        var result = await transport.SendAsync(message, CancellationToken.None);

        if (result.Succeeded)
        {
            email.Status = OutboxEmailStatus.Sent;
            email.SentAt = now;
            email.ProviderMessageId = result.ProviderMessageId;
            email.LastError = null;
            logger.LogInformation("Sent {Kind} email {Id}.", email.Kind, email.OutboxEmailId);
        }
        else if (result.RetryAfter is { } wait)
        {
            // "Slow down" is not the email's fault: it does not use up an attempt.
            email.Attempts--;
            email.NextAttemptAt = now + wait;
            email.LastError = Clip(result.Error);
            return true;
        }
        else if (result.Permanent)
        {
            Fail(email, result.Error ?? "Sending failed.");
        }
        else
        {
            RetryOrFail(email, now, o, result.Error ?? "Sending failed.");
        }
        return false;
    }

    private void RetryOrFail(OutboxEmail email, DateTime now, EmailOptions o, string error)
    {
        if (email.Attempts >= o.MaxAttempts)
        {
            Fail(email, error);
            return;
        }

        // 1, 2, 4, 8 ... minutes, at most an hour.
        email.NextAttemptAt = now.AddMinutes(Math.Min(60, 1 << Math.Min(email.Attempts - 1, 6)));
        email.LastError = Clip(error);
    }

    private void Fail(OutboxEmail email, string error)
    {
        email.Status = OutboxEmailStatus.Failed;
        email.LastError = Clip(error);
        logger.LogWarning("Gave up on {Kind} email {Id}: {Error}", email.Kind, email.OutboxEmailId, email.LastError);
    }

    // LastError is nvarchar(500): SQL Server refuses a longer value and the save would fail on every
    // retry (SQLite in the tests doesn't enforce the length, so this is the only guard).
    private static string? Clip(string? error) => error is { Length: > 500 } ? error[..500] : error;
}
