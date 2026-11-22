using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Accounts;
using TutorObservations.Web.Data.Audit;
using TutorObservations.Web.Data.Mail;

namespace TutorObservations.Tests.Accounts;

public class UserAccountServiceTests : IDisposable
{
    private readonly IdentityTestHost host = new();

    public void Dispose()
    {
        host.Dispose();
        GC.SuppressFinalize(this);
    }

    private UserAccountService Accounts => host.Get<UserAccountService>();

    [Fact]
    public async Task Adding_an_account_puts_it_in_its_role_and_queues_the_invitation()
    {
        var result = await Accounts.CreateAsync(new NewAccount(" Pat Observer ", " pat@kent.edu ", Roles.ProgramAssistant), emailInvitation: true);

        Assert.True(result.Succeeded);
        var pat = await host.Users.FindByEmailAsync("pat@kent.edu");
        Assert.NotNull(pat);
        Assert.Equal("Pat Observer", pat.DisplayName);
        Assert.True(pat.EmailConfirmed);
        Assert.Null(pat.PasswordHash);
        Assert.Equal([Roles.ProgramAssistant], await host.Users.GetRolesAsync(pat));

        var email = Assert.Single(host.Outbox());
        Assert.Equal((OutboxEmailKind.Invitation, OutboxEmailStatus.Pending, pat.Id), (email.Kind, email.Status, email.UserId));

        Assert.Equal([AuditActions.UserCreate, AuditActions.UserEmailQueued], host.AuditEntries().Select(e => e.Action));
    }

    [Fact]
    public async Task Queueing_the_invitation_is_reported_and_logged()
    {
        var result = await Accounts.CreateAsync(new NewAccount("Pat", "pat@kent.edu", Roles.ProgramAssistant), emailInvitation: true);

        Assert.True(result.InvitationQueued);
        var entry = Assert.Single(host.AuditEntries(), e => e.Action == AuditActions.UserEmailQueued);
        Assert.Equal("Queued an invitation email to pat@kent.edu", entry.Summary);
    }

    [Fact]
    public async Task Choosing_to_copy_the_link_queues_no_email()
    {
        Assert.True((await Accounts.CreateAsync(new NewAccount("Pat", "pat@kent.edu", Roles.ProgramAssistant), emailInvitation: false)).Succeeded);
        Assert.Empty(host.Outbox());
    }

    [Fact]
    public async Task With_email_off_no_email_is_queued_even_if_asked()
    {
        using var off = new IdentityTestHost(emailOn: false);
        var accounts = off.Get<UserAccountService>();
        Assert.False(accounts.EmailOn);
        var result = await accounts.CreateAsync(new NewAccount("Pat", "pat@kent.edu", Roles.ProgramAssistant), emailInvitation: true);
        Assert.True(result.Succeeded);
        Assert.False(result.InvitationQueued);
        Assert.Empty(off.Outbox());
        Assert.DoesNotContain(off.AuditEntries(), e => e.Action == AuditActions.UserEmailQueued);
    }

    [Fact]
    public async Task An_unknown_role_is_refused_and_logged()
    {
        var result = await Accounts.CreateAsync(new NewAccount("Pat", "pat@kent.edu", "Admin"), emailInvitation: true);

        Assert.Equal("Choose a valid role.", result.Error);
        Assert.Null(await host.Users.FindByEmailAsync("pat@kent.edu"));
        var entry = Assert.Single(host.AuditEntries());
        Assert.Equal((AuditActions.UserCreate, AuditOutcome.Refused), (entry.Action, entry.Outcome));
    }

    [Fact]
    public async Task An_email_that_already_has_an_account_is_refused()
    {
        await host.AddUserAsync("pat@kent.edu");
        var result = await Accounts.CreateAsync(new NewAccount("Pat Again", "PAT@kent.edu", Roles.GraduateAssistant), emailInvitation: true);

        Assert.False(result.Succeeded);
        Assert.False(result.InvitationQueued);
        Assert.Equal("An account with that email already exists.", result.Error);
        Assert.Empty(host.Outbox());
        var entry = Assert.Single(host.AuditEntries());
        Assert.Equal((AuditActions.UserCreate, AuditOutcome.Refused), (entry.Action, entry.Outcome));
        var pat = await host.Users.FindByEmailAsync("pat@kent.edu");
        Assert.Equal([Roles.ProgramAssistant], await host.Users.GetRolesAsync(pat!));
    }

    [Fact]
    public async Task Emailing_a_password_link_queues_it_and_logs_who_asked()
    {
        var pat = await host.AddUserAsync("pat@kent.edu");
        Assert.True((await host.Users.AddPasswordAsync(pat, "Correct-Horse-9")).Succeeded);
        await Accounts.QueueEmailAsync(pat.Id);

        Assert.Equal(OutboxEmailKind.PasswordLink, Assert.Single(host.Outbox()).Kind);
        var entry = Assert.Single(host.AuditEntries());
        Assert.Equal((AuditActions.UserEmailQueued, "ga@example.com", pat.Id), (entry.Action, entry.UserName, entry.EntityId));
        Assert.Equal("Queued a password link email to pat@kent.edu", entry.Summary);
    }

    [Fact]
    public async Task A_copied_link_resets_the_password_and_is_logged_without_the_link()
    {
        var pat = await host.AddUserAsync("pat@kent.edu");
        var link = (await Accounts.CreatePasswordLinkAsync(pat.Id, new Uri("https://tutorobs.example/"))).Link;

        var token = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(link.Split("?code=")[1]));
        Assert.True((await host.Users.ResetPasswordAsync(pat, token, "Correct-Horse-9")).Succeeded);

        var entry = Assert.Single(host.AuditEntries());
        Assert.Equal(AuditActions.UserResetLink, entry.Action);
        Assert.Equal("Made a one-time password link for pat@kent.edu (valid 3 days)", entry.Summary);
        Assert.DoesNotContain("code=", entry.Summary + entry.Details);
    }

    [Fact]
    public async Task A_failed_role_assignment_leaves_no_account_behind()
    {
        // Removing the GA role also takes it from the signed-in GA, so the Department Head does this.
        host.CurrentUser.Actor = IdentityTestHost.Head;
        using (var db = host.Factory.CreateDbContext())
        {
            db.Roles.RemoveRange(db.Roles.Where(r => r.Name == Roles.GraduateAssistant));
            db.SaveChanges();
        }

        var result = await Accounts.CreateAsync(new NewAccount("Pat", "pat@kent.edu", Roles.GraduateAssistant), emailInvitation: true);

        Assert.Equal("Could not give the account its role.", result.Error);
        Assert.Null(await host.Users.FindByEmailAsync("pat@kent.edu"));
        Assert.Empty(host.Outbox());
        var entry = Assert.Single(host.AuditEntries());
        Assert.Equal((AuditActions.UserCreate, AuditOutcome.Refused), (entry.Action, entry.Outcome));
    }

    [Theory]
    [InlineData("", "Enter a name.")]
    [InlineData("   ", "Enter a name.")]
    [InlineData(null, "Enter a name.")]
    public async Task A_missing_display_name_is_refused(string? name, string error)
    {
        var result = await Accounts.CreateAsync(new NewAccount(name!, "pat@kent.edu", Roles.ProgramAssistant), emailInvitation: true);

        Assert.Equal(error, result.Error);
        Assert.Null(await host.Users.FindByEmailAsync("pat@kent.edu"));
    }

    [Fact]
    public async Task A_display_name_over_100_characters_is_refused()
    {
        var result = await Accounts.CreateAsync(new NewAccount(new string('x', 101), "pat@kent.edu", Roles.ProgramAssistant), emailInvitation: true);

        Assert.Equal("The name can be at most 100 characters.", result.Error);
        Assert.Null(await host.Users.FindByEmailAsync("pat@kent.edu"));
        Assert.Equal(AuditOutcome.Refused, Assert.Single(host.AuditEntries()).Outcome);
    }

    [Fact]
    public async Task A_missing_email_is_refused_without_throwing()
    {
        var result = await Accounts.CreateAsync(new NewAccount("Pat", null!, Roles.ProgramAssistant), emailInvitation: true);

        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task A_second_email_request_while_one_is_pending_is_skipped()
    {
        var pat = await host.AddUserAsync("pat@kent.edu");

        Assert.True((await Accounts.QueueEmailAsync(pat.Id)).Queued);
        Assert.False((await Accounts.QueueEmailAsync(pat.Id)).Queued);

        Assert.Single(host.Outbox());
        Assert.Single(host.AuditEntries());
    }
}
