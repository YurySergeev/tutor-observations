using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Audit;

namespace TutorObservations.Tests.Audit;

// Sign-in, sign-out, password and Users-page entries, against a real Identity user store.
public class AccountAuditTests : IDisposable
{
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestDbFactory factory;
    private readonly ApplicationDbContext identityDb;
    private readonly UserManager<ApplicationUser> users;
    // The admin doing things on the Users page, from 198.51.100.9.
    private readonly FixedCurrentUser current = new(TestAudit.Ga, ipAddress: "198.51.100.9");
    private readonly AccountAudit account;
    private readonly ApplicationUser pat;

    public AccountAuditTests()
    {
        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        identityDb = factory.CreateDbContext();
        identityDb.Database.EnsureCreated();
        identityDb.Roles.AddRange(Roles.All.Select(r => new IdentityRole(r) { NormalizedName = r.ToUpperInvariant() }));
        identityDb.SaveChanges();

        users = new UserManager<ApplicationUser>(
            new UserStore<ApplicationUser, IdentityRole, ApplicationDbContext>(identityDb),
            null!, new PasswordHasher<ApplicationUser>(), [], [], new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(), null!, NullLogger<UserManager<ApplicationUser>>.Instance);

        pat = new ApplicationUser { UserName = "pat@example.com", Email = "pat@example.com", DisplayName = "Pat Observer" };
        Assert.True(users.CreateAsync(pat).GetAwaiter().GetResult().Succeeded);
        Assert.True(users.AddToRoleAsync(pat, Roles.ProgramAssistant).GetAwaiter().GetResult().Succeeded);

        var audit = new AuditLog(factory, new FakeTimeProvider(new DateTimeOffset(2026, 11, 14, 15, 0, 0, TimeSpan.Zero)), current);
        account = new AccountAudit(audit, users);
    }

    public void Dispose()
    {
        users.Dispose();
        identityDb.Dispose();
        connection.Dispose();
        GC.SuppressFinalize(this);
    }

    private List<AuditEntry> Entries() => TestAudit.Entries(factory);

    private static ClaimsPrincipal SignedIn(ApplicationUser user, string role) => new(new ClaimsIdentity(
    [
        new Claim(ClaimTypes.NameIdentifier, user.Id), new Claim(ClaimTypes.Name, user.Email!), new Claim(ClaimTypes.Role, role),
    ], "Identity.Application"));

    [Theory]
    [InlineData("/Account/Manage/ChangePassword", true)]
    [InlineData("/Account/Manage", true)]
    [InlineData("/account/manage/email", true)]
    [InlineData("/Account/ConfirmEmailChange", true)]
    [InlineData("/Account/Login", false)]
    [InlineData("/Account/LoginWith2fa", false)]
    [InlineData("/Account/ManagedElsewhere", false)]
    public void Only_cookie_refreshes_after_a_change_are_not_sign_ins(string path, bool refresh) =>
        Assert.Equal(refresh, AccountAudit.IsCookieRefresh(new PathString(path)));

    [Fact]
    public async Task A_sign_in_is_recorded_for_the_person_signing_in_with_their_address()
    {
        await account.SignedInAsync(SignedIn(pat, Roles.ProgramAssistant));

        var entry = Assert.Single(Entries());
        Assert.Equal((AuditActions.SignIn, AuditOutcome.Succeeded, "Signed in"), (entry.Action, entry.Outcome, entry.Summary));
        Assert.Equal((pat.Id, "pat@example.com", Roles.ProgramAssistant), (entry.UserId, entry.UserName, entry.Role));
        Assert.Equal(("User", pat.Id), (entry.EntityType, entry.EntityId));
        Assert.Equal("198.51.100.9", entry.IpAddress);
    }

    [Fact]
    public async Task A_failed_sign_in_names_the_account_when_the_email_belongs_to_one()
    {
        await account.SignInFailedAsync("  PAT@example.com ", "wrong email or password");

        var entry = Assert.Single(Entries());
        Assert.Equal((AuditActions.SignInFailed, AuditOutcome.Refused), (entry.Action, entry.Outcome));
        Assert.Equal("Wrong email or password (pat@example.com)", entry.Summary);
        Assert.Equal((pat.Id, Roles.ProgramAssistant), (entry.UserId, entry.Role));
        Assert.Equal("198.51.100.9", entry.IpAddress);
    }

    [Fact]
    public async Task A_failed_sign_in_with_an_unknown_email_keeps_what_was_typed()
    {
        await account.SignInFailedAsync("nobody@example.com", "wrong email or password");
        await account.SignInFailedAsync((string?)null, "passkey not accepted");

        var entries = Entries();
        Assert.Equal((null, "nobody@example.com"), (entries[0].UserId, entries[0].UserName));
        Assert.Equal(AuditActor.AnonymousName, entries[1].UserName);
        Assert.Equal("Passkey not accepted (anonymous)", entries[1].Summary);
    }

    [Fact]
    public async Task Lockouts_and_bad_codes_are_recorded_against_the_account()
    {
        await account.SignInFailedAsync(pat, "wrong authenticator code");
        await account.LockedOutAsync(pat);
        await account.LockedOutAsync("pat@example.com");

        Assert.Equal(
        [
            (AuditActions.SignInFailed, "Wrong authenticator code (pat@example.com)"),
            (AuditActions.LockedOut, "Locked out after too many failed sign-ins (pat@example.com)"),
            (AuditActions.LockedOut, "Locked out after too many failed sign-ins (pat@example.com)"),
        ], Entries().Select(e => (e.Action, e.Summary)));
        Assert.All(Entries(), e => Assert.Equal(pat.Id, e.UserId));
    }

    [Fact]
    public async Task A_sign_out_is_recorded_for_who_signed_out()
    {
        await account.SignedOutAsync(SignedIn(pat, Roles.ProgramAssistant));

        var entry = Assert.Single(Entries());
        Assert.Equal((AuditActions.SignOut, pat.Id, "Signed out"), (entry.Action, entry.UserId, entry.Summary));
    }

    [Fact]
    public async Task A_password_change_records_what_happened_and_never_the_password()
    {
        // The pages pass Identity's reasons for a refusal; those describe the rule, not the password.
        const string newPassword = "Correct-Horse-9";
        var describer = new IdentityErrorDescriber();
        await account.PasswordChangedAsync(pat, "Set their password with a one-time link",
            string.Join(" ", describer.PasswordTooShort(10).Description, describer.InvalidToken().Description));
        Assert.True((await users.AddPasswordAsync(pat, newPassword)).Succeeded);
        await account.PasswordChangedAsync(pat, "Set their password with a one-time link");

        var entries = Entries();
        Assert.Equal(AuditOutcome.Refused, entries[0].Outcome);
        Assert.StartsWith("Set their password with a one-time link: Passwords must", entries[0].Summary);
        Assert.Equal((AuditOutcome.Succeeded, "Set their password with a one-time link"), (entries[1].Outcome, entries[1].Summary));
        Assert.All(entries, e =>
        {
            Assert.Equal(pat.Id, e.UserId);
            Assert.DoesNotContain("short", e.Summary + e.Details);
            Assert.DoesNotContain(newPassword, e.Summary + e.Details);
        });
    }

    [Fact]
    public async Task Users_page_actions_are_recorded_as_the_admin_against_the_account()
    {
        await account.UserAdminAsync(AuditActions.UserCreate, pat, "Added Pat Observer (pat@example.com) as Program Assistant",
            details: new { Email = "pat@example.com", Role = Roles.ProgramAssistant });
        await account.UserAdminAsync(AuditActions.UserResetLink, pat, "Made a one-time password link for pat@example.com (valid 3 days)");
        await account.UserAdminRefusedAsync(AuditActions.UserCreate, "pat@example.com: Email 'pat@example.com' is already taken.");

        var entries = Entries();
        Assert.All(entries, e => Assert.Equal(("ga@example.com", Roles.GraduateAssistant), (e.UserName, e.Role)));
        Assert.Equal(("User", pat.Id), (entries[0].EntityType, entries[0].EntityId));
        Assert.Contains("\"Role\":\"PA\"", entries[0].Details);
        // Not an account event of the GA's own, so no address is kept.
        Assert.All(entries, e => Assert.Null(e.IpAddress));
        Assert.Equal(AuditOutcome.Refused, entries[2].Outcome);
        Assert.Null(entries[2].EntityId);
    }
}
