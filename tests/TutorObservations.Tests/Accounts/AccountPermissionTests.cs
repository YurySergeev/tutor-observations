using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Accounts;
using TutorObservations.Web.Data.Administration;
using TutorObservations.Web.Data.Audit;

namespace TutorObservations.Tests.Accounts;

// UserAccountService applies UserAdministrationService's rules: a GA or the Department Head adds
// accounts, and only the Department Head adds, emails or makes a link for a Department Head.
public class AccountPermissionTests : IDisposable
{
    private readonly IdentityTestHost host = new();

    public void Dispose()
    {
        host.Dispose();
        GC.SuppressFinalize(this);
    }

    private UserAccountService Accounts => host.Get<UserAccountService>();

    [Fact]
    public async Task A_GA_cannot_add_a_Department_Head()
    {
        var result = await Accounts.CreateAsync(new NewAccount("Big Boss", "boss@kent.edu", Roles.DepartmentHead), emailInvitation: true);

        Assert.Equal("Only the Department Head can add Department Head accounts.", result.Error);
        Assert.Null(await host.Users.FindByEmailAsync("boss@kent.edu"));
        Assert.Empty(host.Outbox());
        Assert.Equal(AuditOutcome.Refused, Assert.Single(host.AuditEntries()).Outcome);
    }

    [Fact]
    public async Task The_Department_Head_can_add_a_Department_Head()
    {
        host.CurrentUser.Actor = IdentityTestHost.Head;

        var result = await Accounts.CreateAsync(new NewAccount("Big Boss", "boss@kent.edu", Roles.DepartmentHead), emailInvitation: true);

        Assert.True(result.Succeeded);
        Assert.True(result.InvitationQueued);
    }

    [Fact]
    public async Task A_PA_cannot_add_anyone()
    {
        var pa = await host.AddUserAsync("pa2@kent.edu");
        host.CurrentUser.Actor = new AuditActor(pa.Id, "pa2@kent.edu", Roles.ProgramAssistant);

        var result = await Accounts.CreateAsync(new NewAccount("Pat", "pat@kent.edu", Roles.ProgramAssistant), emailInvitation: true);
        var bulk = await Accounts.CreateBulkAsync("Pat, pat@kent.edu, PA", Roles.ProgramAssistant, emailInvitations: true);

        Assert.Equal("Only Graduate Assistants and the Department Head can manage users.", result.Error);
        Assert.Equal(result.Error, bulk.Error);
        Assert.Null(await host.Users.FindByEmailAsync("pat@kent.edu"));
    }

    [Fact]
    public async Task A_GA_cannot_email_or_make_a_link_for_a_Department_Head()
    {
        var boss = await host.AddUserAsync("boss@kent.edu", role: Roles.DepartmentHead);

        await Assert.ThrowsAsync<UserAdministrationException>(() => Accounts.QueueEmailAsync(boss.Id));
        await Assert.ThrowsAsync<UserAdministrationException>(() =>
            Accounts.CreatePasswordLinkAsync(boss.Id, new Uri("https://tutorobs.example/")));

        Assert.Empty(host.Outbox());
        Assert.All(host.AuditEntries(), e => Assert.Equal(AuditOutcome.Refused, e.Outcome));
        Assert.Equal(2, host.AuditEntries().Count);
    }

    [Fact]
    public async Task A_disabled_user_is_not_emailed()
    {
        var pat = await host.AddUserAsync("pat@kent.edu");
        await host.Users.SetLockoutEnabledAsync(pat, true);
        await host.Users.SetLockoutEndDateAsync(pat, DateTimeOffset.MaxValue);

        var refused = await Assert.ThrowsAsync<UserAdministrationException>(() => Accounts.QueueEmailAsync(pat.Id));

        Assert.Equal("Enable pat@kent.edu before emailing them a password link.", refused.Message);
        Assert.Empty(host.Outbox());
    }

    [Fact]
    public async Task A_GA_bulk_add_skips_Department_Head_rows_and_adds_the_rest()
    {
        const string list = """
            Jordan Lee, jlee@kent.edu, PA
            Big Boss, boss@kent.edu, Dept Head
            """;

        var preview = await Accounts.PreviewBulkAsync(list, Roles.ProgramAssistant);
        var result = await Accounts.CreateBulkAsync(list, Roles.ProgramAssistant, emailInvitations: false);

        Assert.Equal(["Only the Department Head can add Department Head accounts."], preview.Rows[1].Problems);
        Assert.Equal(1, preview.ReadyCount);
        Assert.Equal(1, result.CreatedCount);
        Assert.Null(await host.Users.FindByEmailAsync("boss@kent.edu"));
    }

    [Fact]
    public async Task A_GA_cannot_make_Department_Head_the_bulk_default_role()
    {
        var preview = await Accounts.PreviewBulkAsync("Jordan Lee, jlee@kent.edu", Roles.DepartmentHead);

        Assert.Empty(preview.Rows);
        Assert.StartsWith("Only the Department Head can add Department Head accounts.", preview.Error);
    }
}
