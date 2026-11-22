using System.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using TutorObservations.Web.Data.Audit;

namespace TutorObservations.Web.Data.Administration;

public sealed class UserAdministrationException(string message) : Exception(message);
public sealed record UserAdminAccess(string UserId, bool IsDepartmentHead, AuditActor Actor)
{
    public IReadOnlyList<string> AssignableRoles => IsDepartmentHead ? Roles.All : [Roles.ProgramAssistant, Roles.GraduateAssistant];
    public bool CanManage(IEnumerable<string> targetRoles) => IsDepartmentHead || !targetRoles.Contains(Roles.DepartmentHead);
}

// Who may manage which accounts, and the account changes other than adding people: role changes,
// deleting and disabling. Adding accounts, password links and emails are in UserAccountService,
// which asks this service for the same checks (GetAccessAsync, GetManagedUserAsync).
// Identity and its audit entry share the scoped Identity DbContext and transaction. Every action
// re-reads the actor's stored roles: an old cookie or a forged form cannot grant admin powers.
public sealed class UserAdministrationService(UserManager<ApplicationUser> users, ApplicationDbContext db,
    AuditLog audit, ICurrentUser currentUser)
{
    public async Task<UserAdminAccess> GetAccessAsync()
    {
        var claimed = await currentUser.GetAsync();
        var user = claimed.UserId is { } id ? await users.FindByIdAsync(id) : null;
        if (user is null || await users.IsLockedOutAsync(user))
            throw new UserAdministrationException("Your account cannot manage users. Sign in again with an administrator account.");
        var roles = await users.GetRolesAsync(user);
        if (!roles.Contains(Roles.GraduateAssistant) && !roles.Contains(Roles.DepartmentHead))
            throw new UserAdministrationException("Only Graduate Assistants and the Department Head can manage users.");
        var head = roles.Contains(Roles.DepartmentHead);
        return new(user.Id, head, new AuditActor(user.Id, user.Email ?? user.UserName ?? user.Id,
            head ? Roles.DepartmentHead : Roles.GraduateAssistant));
    }

    public Task<bool> ChangeRoleAsync(string userId, string role) =>
        ExecuteAsync(AuditActions.UserRoleChange, userId, async access =>
        {
            var (user, before) = await TargetAsync(access, userId);
            RequireOtherAccount(access, user, "change the role of");
            RequireAssignable(access, role);
            if (before.Count == 1 && before[0] == role) return (false, (AuditRecord?)null);
            if (before.Count > 0) Check(await users.RemoveFromRolesAsync(user, before));
            Check(await users.AddToRoleAsync(user, role));
            Check(await users.UpdateSecurityStampAsync(user));
            return (true, new AuditRecord(AuditActions.UserRoleChange,
                $"Changed {user.Email} from {string.Join(", ", before.Select(Roles.DisplayName))} to {Roles.DisplayName(role)}",
                EntityType: "User", EntityId: user.Id, Details: new { Before = before, After = role }));
        });

    public Task<bool> DeleteAsync(string userId) =>
        ExecuteAsync(AuditActions.UserDelete, userId, async access =>
        {
            var (user, roles) = await TargetAsync(access, userId);
            RequireOtherAccount(access, user, "delete");
            var email = user.Email;
            Check(await users.DeleteAsync(user));
            return (true, new AuditRecord(AuditActions.UserDelete, $"Deleted the login account for {email}; observation history kept",
                EntityType: "User", EntityId: userId, Details: new { Email = email, Roles = roles }));
        });

    public Task<bool> SetDisabledAsync(string userId, bool disabled) =>
        ExecuteAsync(disabled ? AuditActions.UserLock : AuditActions.UserUnlock, userId, async access =>
        {
            var (user, _) = await TargetAsync(access, userId);
            if (disabled) RequireOtherAccount(access, user, "disable");
            Check(await users.SetLockoutEnabledAsync(user, true));
            Check(await users.SetLockoutEndDateAsync(user, disabled ? DateTimeOffset.MaxValue : null));
            if (!disabled) Check(await users.ResetAccessFailedCountAsync(user));
            Check(await users.UpdateSecurityStampAsync(user));
            return (true, new AuditRecord(disabled ? AuditActions.UserLock : AuditActions.UserUnlock,
                $"{(disabled ? "Disabled" : "Enabled")} {user.Email}", EntityType: "User", EntityId: user.Id));
        });

    // The account, if the signed-in admin may manage it (only the Department Head manages Department
    // Head accounts). A refusal is recorded under action. For UserAccountService: password links and emails.
    public Task<ApplicationUser> GetManagedUserAsync(string userId, string action) =>
        ExecuteAsync(action, userId, async access =>
        {
            var (user, _) = await TargetAsync(access, userId);
            return (user, (AuditRecord?)null);
        });

    // Disabled by an admin: locked until far in the future (a wrong-password lockout is short).
    public static bool IsDisabled(ApplicationUser user) =>
        user.LockoutEnd is { } end && end > DateTimeOffset.UtcNow.AddYears(50);

    private async Task<(ApplicationUser User, IList<string> Roles)> TargetAsync(UserAdminAccess access, string id)
    {
        var user = await users.FindByIdAsync(id) ?? throw new UserAdministrationException("User not found. Refresh the list.");
        var roles = await users.GetRolesAsync(user);
        if (!access.CanManage(roles))
            throw new UserAdministrationException("Only the Department Head can manage Department Head accounts.");
        return (user, roles);
    }

    private static void RequireAssignable(UserAdminAccess access, string role)
    {
        if (!Roles.All.Contains(role)) throw new UserAdministrationException("Choose a valid role.");
        if (!access.AssignableRoles.Contains(role))
            throw new UserAdministrationException("Only the Department Head can assign the Department Head role.");
    }

    private static void RequireOtherAccount(UserAdminAccess access, ApplicationUser target, string action)
    {
        if (target.Id == access.UserId)
            throw new UserAdministrationException($"You can't {action} your own account.");
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded) throw new UserAdministrationException(string.Join(" ", result.Errors.Select(e => e.Description)));
    }

    private async Task<T> ExecuteAsync<T>(string action, string? targetId,
        Func<UserAdminAccess, Task<(T Value, AuditRecord? Record)>> work)
    {
        AuditActor? actor = null;
        try
        {
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
                var access = await GetAccessAsync();
                actor = access.Actor;
                var (value, record) = await work(access);
                if (record is not null) await audit.AddAsync(db, record, actor);
                await db.SaveChangesAsync();
                await transaction.CommitAsync();
                return value;
            });
        }
        catch (UserAdministrationException ex)
        {
            db.ChangeTracker.Clear();
            await audit.RecordAsync(new AuditRecord(action, $"User management refused: {ex.Message}", AuditOutcome.Refused,
                "User", targetId), actor);
            throw;
        }
        catch
        {
            db.ChangeTracker.Clear();
            throw;
        }
    }
}
