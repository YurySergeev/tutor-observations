using System.Security.Claims;
using Microsoft.AspNetCore.Identity;

namespace TutorObservations.Web.Data.Audit;

// Sign-in, sign-out, password and Users-page events for the audit log. These happen on the
// Identity pages and endpoints, mostly before or after someone is signed in, so "who" is worked out
// here from the account rather than from the current user. The IP address is kept for the account
// events only (AuditLog decides that). Passwords, codes and links never reach this class.
public sealed class AccountAudit(AuditLog audit, UserManager<ApplicationUser> users)
{
    // Pages that re-issue the sign-in cookie after a change (password, email, linked logins). The
    // cookie's "signed in" event fires for those too, but nobody signed in.
    private static readonly string[] CookieRefreshPaths = ["/Account/Manage", "/Account/ConfirmEmailChange"];

    public static bool IsCookieRefresh(PathString path) =>
        CookieRefreshPaths.Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase));

    // Called from the sign-in cookie's OnSignedIn event, so every way in (password, passkey,
    // two-factor code, recovery code) is recorded once, in one place.
    public Task SignedInAsync(ClaimsPrincipal principal)
    {
        var actor = AuditActor.From(principal);
        return audit.RecordAsync(new AuditRecord(AuditActions.SignIn, "Signed in", EntityType: "User", EntityId: actor.UserId), actor);
    }

    // email: what was typed. The entry names the account when one has that email, so a GA can see
    // repeated failures against one person; otherwise it records the email as typed.
    public async Task SignInFailedAsync(string? email, string reason) =>
        await RecordAsync(AuditActions.SignInFailed, await ActorForEmailAsync(email), reason);

    public async Task SignInFailedAsync(ApplicationUser user, string reason) =>
        await RecordAsync(AuditActions.SignInFailed, await ActorForAsync(user), reason);

    public async Task LockedOutAsync(string? email) =>
        await RecordAsync(AuditActions.LockedOut, await ActorForEmailAsync(email), "locked out after too many failed sign-ins");

    public async Task LockedOutAsync(ApplicationUser user) =>
        await RecordAsync(AuditActions.LockedOut, await ActorForAsync(user), "locked out after too many failed sign-ins");

    public Task SignedOutAsync(ClaimsPrincipal principal)
    {
        var actor = AuditActor.From(principal);
        return audit.RecordAsync(new AuditRecord(AuditActions.SignOut, "Signed out", EntityType: "User", EntityId: actor.UserId), actor);
    }

    // how: "Changed their password", "Set their password with a one-time link", ...
    // A refusal records why (for example "the current password was wrong"), never what was typed.
    public async Task PasswordChangedAsync(ApplicationUser user, string how, string? refusedBecause = null)
    {
        var actor = await ActorForAsync(user);
        await audit.RecordAsync(new AuditRecord(AuditActions.PasswordChanged,
            refusedBecause is null ? how : $"{how}: {refusedBecause}",
            refusedBecause is null ? AuditOutcome.Succeeded : AuditOutcome.Refused,
            "User", user.Id), actor);
    }

    // The Users page. Done by the signed-in GA or Dept Head, to the target account.
    public Task UserAdminAsync(string action, ApplicationUser target, string summary,
        AuditOutcome outcome = AuditOutcome.Succeeded, object? details = null) =>
        audit.RecordAsync(new AuditRecord(action, summary, outcome, "User", target.Id, details));

    // Refused before there is a target, for example an email that is already taken.
    public Task UserAdminRefusedAsync(string action, string summary) =>
        audit.RecordAsync(new AuditRecord(action, summary, AuditOutcome.Refused, "User"));

    // One line for a bulk add, beside the user.create entry for each account it made.
    public Task UsersAddedInBulkAsync(int added, int skipped) =>
        audit.RecordAsync(new AuditRecord(AuditActions.UserBulkCreate,
            $"Added {added} user{(added == 1 ? "" : "s")} in bulk" + (skipped > 0 ? $", skipped {skipped}" : ""),
            added > 0 ? AuditOutcome.Succeeded : AuditOutcome.Refused,
            "User", null, new { Added = added, Skipped = skipped }));

    private Task RecordAsync(string action, AuditActor actor, string reason) =>
        audit.RecordAsync(new AuditRecord(action, $"{Capitalise(reason)} ({actor.UserName})", AuditOutcome.Refused,
            "User", actor.UserId), actor);

    private async Task<AuditActor> ActorForEmailAsync(string? email)
    {
        var typed = email?.Trim();
        if (string.IsNullOrEmpty(typed))
        {
            return AuditActor.Anonymous();
        }
        return await users.FindByEmailAsync(typed) is { } user ? await ActorForAsync(user) : AuditActor.Anonymous(typed);
    }

    private async Task<AuditActor> ActorForAsync(ApplicationUser user)
    {
        var roles = await users.GetRolesAsync(user);
        var role = Roles.All.Reverse().FirstOrDefault(roles.Contains);
        return new AuditActor(user.Id, user.Email ?? user.UserName ?? user.Id, role);
    }

    private static string Capitalise(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
