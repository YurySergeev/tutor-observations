using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TutorObservations.Web.Data.Audit;
using TutorObservations.Web.Data.Mail;

namespace TutorObservations.Web.Data.Accounts;

public sealed record NewAccount(string DisplayName, string Email, string Role);

public sealed record CreateAccountResult(ApplicationUser? User, string? Error, bool InvitationQueued = false)
{
    public bool Succeeded => User is not null;
}

public sealed record BulkPreview(IReadOnlyList<BulkRow> Rows, string? Error)
{
    public int ReadyCount => Rows.Count(r => r.Ok);
}

// Emailed: an invitation email was queued for this account.
public sealed record BulkOutcome(BulkRow Row, bool Created, string? Error, bool Emailed = false);

public sealed record BulkResult(IReadOnlyList<BulkOutcome> Outcomes, string? Error)
{
    public int CreatedCount => Outcomes.Count(o => o.Created);
}

// How a new user gets their first password link (the form value on the Users pages).
public static class LinkDelivery
{
    public const string Email = "email";
    public const string Copy = "copy";
}

// Adding staff accounts and getting them their one-time password link, one at a time or in bulk.
// The Users pages call this; only DbInitializer creates accounts any other way. Pages that call it
// are limited to Roles.Admins.
public sealed class UserAccountService(
    UserManager<ApplicationUser> users,
    AccountAudit accountAudit,
    EmailOutbox outbox,
    IOptions<DataProtectionTokenProviderOptions> tokenOptions,
    IOptions<EmailOptions> emailOptions,
    ILogger<UserAccountService> logger)
{
    private const int MaxNameLength = 100; // ApplicationUser.DisplayName [MaxLength(100)]

    public bool EmailOn => outbox.On;

    // The most invitations that go out in an hour (the sending limit).
    public int EmailsPerHour => emailOptions.Value.MaxPerHour;

    public string LinkExpiry => PasswordLink.ExpiryText(tokenOptions.Value.TokenLifespan);

    // No password yet: the user sets it with the one-time link (emailed, or copied by the admin).
    public async Task<CreateAccountResult> CreateAsync(NewAccount account, bool emailInvitation)
    {
        var email = (account.Email ?? "").Trim();
        var name = (account.DisplayName ?? "").Trim();
        if (!Roles.All.Contains(account.Role))
        {
            return await RefuseAsync(email, "Choose a valid role.");
        }
        if (name.Length == 0)
        {
            return await RefuseAsync(email, "Enter a name.");
        }
        if (name.Length > MaxNameLength)
        {
            return await RefuseAsync(email, $"The name can be at most {MaxNameLength} characters.");
        }
        if (email.Length > 0 && await users.FindByEmailAsync(email) is not null)
        {
            return await RefuseAsync(email, "An account with that email already exists.");
        }

        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            DisplayName = name,
        };
        var created = await users.CreateAsync(user);
        if (!created.Succeeded)
        {
            return await RefuseAsync(email, string.Join(" ", created.Errors.Select(e => e.Description)));
        }

        if (!await TryAddToRoleAsync(user, account.Role))
        {
            // An account without its role could sign in and see nothing: leave no half-made account behind.
            await users.DeleteAsync(user);
            return await RefuseAsync(email, "Could not give the account its role.");
        }

        await accountAudit.UserAdminAsync(AuditActions.UserCreate, user,
            $"Added {user.DisplayName} ({email}) as {Roles.DisplayName(account.Role)}",
            details: new { Email = email, Role = account.Role });

        var queued = false;
        if (emailInvitation && EmailOn)
        {
            try
            {
                queued = await QueueEmailAsync(user, OutboxEmailKind.Invitation);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The account exists; the admin can still send the link by hand or queue the email again.
                logger.LogWarning("Could not queue the invitation email ({ExceptionType})", ex.GetType().Name);
            }
        }
        return new CreateAccountResult(user, null, queued);
    }

    // What CreateBulkAsync would do with this text. Changes nothing.
    public async Task<BulkPreview> PreviewBulkAsync(string? text, string defaultRole)
    {
        // The email becomes the user name, so check it against what Identity will accept.
        var parsed = BulkAccountParser.Parse(text, defaultRole, users.Options.User.AllowedUserNameCharacters);
        if (parsed.Error is not null)
        {
            return new BulkPreview([], parsed.Error);
        }

        var rows = new List<BulkRow>(parsed.Rows.Count);
        foreach (var row in parsed.Rows)
        {
            rows.Add(row.Ok && await users.FindByEmailAsync(row.Email) is not null
                ? row with { Problems = ["Already has an account"] }
                : row);
        }
        return new BulkPreview(rows, null);
    }

    // Checks the text again (it may have changed since the preview), then adds every ready row and
    // skips the rest. Each account is its own save, so people already added stay added if a later one
    // fails. An unexpected exception stops the run (see below) and the result says where.
    public async Task<BulkResult> CreateBulkAsync(string? text, string defaultRole, bool emailInvitations)
    {
        var preview = await PreviewBulkAsync(text, defaultRole);
        if (preview.Error is not null)
        {
            return new BulkResult([], preview.Error);
        }

        var outcomes = new List<BulkOutcome>(preview.Rows.Count);
        string? stopped = null;
        foreach (var row in preview.Rows)
        {
            if (stopped is not null)
            {
                outcomes.Add(new BulkOutcome(row, false, "Not tried"));
                continue;
            }
            if (!row.Ok)
            {
                outcomes.Add(new BulkOutcome(row, false, string.Join("; ", row.Problems)));
                continue;
            }

            try
            {
                var created = await CreateAsync(new NewAccount(row.DisplayName, row.Email, row.Role), emailInvitations);
                outcomes.Add(new BulkOutcome(row, created.Succeeded, created.Error, created.InvitationQueued));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Type name only: the message may contain the email. After a failed save the user stays tracked
                // in Identity's scoped DbContext, so later saves would fail too: stop here.
                logger.LogWarning("Bulk add stopped at line {Line} ({ExceptionType})", row.Line, ex.GetType().Name);
                outcomes.Add(new BulkOutcome(row, false, "Could not add (database error)"));
                stopped = row.Line.ToString();
            }
        }

        var added = outcomes.Count(o => o.Created);
        await accountAudit.UsersAddedInBulkAsync(added, outcomes.Count - added);
        return new BulkResult(outcomes, stopped is null ? null
            : $"Stopped at line {stopped} after adding {added}. Paste the same list again and press Check: people already added will be skipped.");
    }

    // Returns false when the user already has an email waiting, so nothing new was queued.
    // Throws when email is off: callers check EmailOn first.
    public async Task<bool> QueueEmailAsync(ApplicationUser user, OutboxEmailKind kind)
    {
        if (!await outbox.QueueAsync(user, kind))
        {
            return false;
        }
        await accountAudit.UserAdminAsync(AuditActions.UserEmailQueued, user,
            kind == OutboxEmailKind.Invitation
                ? $"Queued an invitation email to {user.Email}"
                : $"Queued a password link email to {user.Email}");
        return true;
    }

    private async Task<bool> TryAddToRoleAsync(ApplicationUser user, string role)
    {
        try
        {
            return (await users.AddToRoleAsync(user, role)).Succeeded;
        }
        catch (InvalidOperationException)
        {
            return false; // the role does not exist
        }
    }

    // For an admin to copy and send by hand. The link is returned, never stored or logged.
    public async Task<string> CreatePasswordLinkAsync(ApplicationUser user, Uri site)
    {
        var link = PasswordLink.Build(site, await users.GeneratePasswordResetTokenAsync(user));
        await accountAudit.UserAdminAsync(AuditActions.UserResetLink, user,
            $"Made a one-time password link for {user.Email} (valid {LinkExpiry})");
        return link;
    }

    private async Task<CreateAccountResult> RefuseAsync(string email, string error)
    {
        await accountAudit.UserAdminRefusedAsync(AuditActions.UserCreate, $"{email}: {error}");
        return new CreateAccountResult(null, error);
    }
}
