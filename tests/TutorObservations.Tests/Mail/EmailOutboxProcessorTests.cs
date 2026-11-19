using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using TutorObservations.Tests.Accounts;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Mail;

namespace TutorObservations.Tests.Mail;

public class EmailOutboxProcessorTests : IDisposable
{
    private readonly IdentityTestHost host = new();

    public void Dispose()
    {
        host.Dispose();
    }

    private DateTime Now => host.Clock.GetUtcNow().UtcDateTime;
    private EmailOutbox Outbox => host.Get<EmailOutbox>();
    private EmailOutboxProcessor Processor => host.Get<EmailOutboxProcessor>();

    [Fact]
    public async Task Nothing_waiting_sends_nothing_and_asks_not_to_be_called_back()
    {
        Assert.Null(await Processor.ProcessDueAsync());
        Assert.Empty(host.Mail.Attempts);
    }

    [Fact]
    public async Task A_queued_invitation_is_sent_with_a_link_that_really_resets_the_password()
    {
        var pat = await host.AddUserAsync("pat@kent.edu");
        await Outbox.QueueAsync(pat, OutboxEmailKind.Invitation);

        Assert.Null(await Processor.ProcessDueAsync());

        var sent = Assert.Single(host.Mail.Sent);
        Assert.Equal("pat@kent.edu", sent.To);
        Assert.Equal("Your Tutoring Observation Platform account", sent.Subject);

        var row = Assert.Single(host.Outbox());
        Assert.Equal((OutboxEmailStatus.Sent, (DateTime?)Now, "op-1", 1), (row.Status, row.SentAt, row.ProviderMessageId, row.Attempts));
        Assert.Equal("ga@example.com", row.RequestedBy);

        var code = sent.PlainText.Split("?code=")[1].Split('\n')[0];
        var token = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(code));
        var reset = await host.Users.ResetPasswordAsync(pat, token, "Correct-Horse-9");
        Assert.True(reset.Succeeded);
    }

    [Fact]
    public async Task The_link_is_never_stored_in_the_outbox()
    {
        var pat = await host.AddUserAsync("pat@kent.edu");
        await Outbox.QueueAsync(pat, OutboxEmailKind.PasswordLink);
        await Processor.ProcessDueAsync();

        var code = host.Mail.Sent[0].PlainText.Split("?code=")[1].Split('\n')[0];
        var row = Assert.Single(host.Outbox());
        Assert.DoesNotContain(code, string.Join("|", row.ToAddress, row.RequestedBy, row.LastError, row.ProviderMessageId));
    }

    [Fact]
    public async Task Sends_stop_at_the_per_minute_limit_and_resume_when_it_allows()
    {
        for (var i = 1; i <= 7; i++)
        {
            await Outbox.QueueAsync(await host.AddUserAsync($"pa{i}@kent.edu"), OutboxEmailKind.Invitation);
        }

        var callBack = await Processor.ProcessDueAsync();

        Assert.Equal(5, host.Mail.Sent.Count);
        Assert.Equal(Now.AddMinutes(1) + SendingLimits.Margin, callBack);

        host.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(await Processor.ProcessDueAsync());
        Assert.Equal(7, host.Mail.Sent.Count);
    }

    [Fact]
    public async Task Slow_down_from_the_service_waits_without_using_up_an_attempt()
    {
        await Outbox.QueueAsync(await host.AddUserAsync("pat@kent.edu"), OutboxEmailKind.Invitation);
        host.Mail.Results.Enqueue(MailSendResult.Throttled(TimeSpan.FromSeconds(90)));

        var callBack = await Processor.ProcessDueAsync();

        var row = Assert.Single(host.Outbox());
        Assert.Equal((OutboxEmailStatus.Pending, 0, Now.AddSeconds(90)), (row.Status, row.Attempts, row.NextAttemptAt));
        Assert.Equal(Now.AddSeconds(90), callBack);
    }

    [Fact]
    public async Task A_passing_failure_is_retried_later_then_given_up_after_max_attempts()
    {
        await Outbox.QueueAsync(await host.AddUserAsync("pat@kent.edu"), OutboxEmailKind.Invitation);
        for (var i = 0; i < 3; i++)
        {
            host.Mail.Results.Enqueue(MailSendResult.Failed("503 ServiceUnavailable", permanent: false));
        }

        Assert.Equal(Now.AddMinutes(1), await Processor.ProcessDueAsync());   // attempt 1, retry in 1 min
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(Now.AddMinutes(2), await Processor.ProcessDueAsync());   // attempt 2, retry in 2 min
        host.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Null(await Processor.ProcessDueAsync());                       // attempt 3 = MaxAttempts

        var row = Assert.Single(host.Outbox());
        Assert.Equal((OutboxEmailStatus.Failed, 3, "503 ServiceUnavailable"), (row.Status, row.Attempts, row.LastError));
    }

    [Fact]
    public async Task Slow_down_stops_the_pass()
    {
        await Outbox.QueueAsync(await host.AddUserAsync("pa1@kent.edu"), OutboxEmailKind.Invitation);
        await Outbox.QueueAsync(await host.AddUserAsync("pa2@kent.edu"), OutboxEmailKind.Invitation);
        host.Mail.Results.Enqueue(MailSendResult.Throttled(TimeSpan.FromSeconds(90)));

        var callBack = await Processor.ProcessDueAsync();

        Assert.Single(host.Mail.Attempts);
        Assert.Equal(Now.AddSeconds(90), callBack);
    }

    [Fact]
    public async Task The_wake_time_is_utc()
    {
        await Outbox.QueueAsync(await host.AddUserAsync("pat@kent.edu"), OutboxEmailKind.Invitation);
        host.Mail.Results.Enqueue(MailSendResult.Failed("503", permanent: false));
        await Processor.ProcessDueAsync();

        var callBack = await Processor.ProcessDueAsync();

        Assert.Equal(DateTimeKind.Utc, callBack!.Value.Kind);
    }

    [Fact]
    public async Task An_account_without_an_address_fails_and_the_next_still_goes()
    {
        var noAddress = await host.AddUserAsync("none@kent.edu");
        await Outbox.QueueAsync(noAddress, OutboxEmailKind.Invitation);
        await Outbox.QueueAsync(await host.AddUserAsync("pat@kent.edu"), OutboxEmailKind.Invitation);
        using (var db = host.Factory.CreateDbContext())
        {
            var u = db.Users.Single(x => x.Id == noAddress.Id);
            u.Email = null;
            u.NormalizedEmail = null;
            db.SaveChanges();
        }

        Assert.Null(await Processor.ProcessDueAsync());

        var rows = host.Outbox();
        Assert.Equal((OutboxEmailStatus.Failed, (DateTime?)null), (rows[0].Status, rows[0].LastAttemptAt));
        Assert.Equal(OutboxEmailStatus.Sent, rows[1].Status);
        Assert.Equal("pat@kent.edu", Assert.Single(host.Mail.Sent).To);
    }

    [Fact]
    public async Task Stopping_mid_send_still_records_it()
    {
        await Outbox.QueueAsync(await host.AddUserAsync("pa1@kent.edu"), OutboxEmailKind.Invitation);
        await Outbox.QueueAsync(await host.AddUserAsync("pa2@kent.edu"), OutboxEmailKind.Invitation);
        using var cts = new CancellationTokenSource();
        host.Mail.OnSend = cts.Cancel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Processor.ProcessDueAsync(cts.Token));

        var rows = host.Outbox();
        Assert.Equal((OutboxEmailStatus.Sent, 1), (rows[0].Status, rows[0].Attempts));
        Assert.Equal(OutboxEmailStatus.Pending, rows[1].Status);
    }

    [Fact]
    public async Task A_disabled_account_gets_no_link()
    {
        var pat = await host.AddUserAsync("pat@kent.edu");
        await Outbox.QueueAsync(pat, OutboxEmailKind.PasswordLink);
        await host.Users.SetLockoutEndDateAsync(pat, DateTimeOffset.MaxValue);

        Assert.Null(await Processor.ProcessDueAsync());

        Assert.Empty(host.Mail.Attempts);
        var row = Assert.Single(host.Outbox());
        Assert.Equal((OutboxEmailStatus.Failed, "The account is disabled"), (row.Status, row.LastError));
    }

    [Fact]
    public async Task A_temporarily_locked_account_still_gets_its_link()
    {
        var pat = await host.AddUserAsync("pat@kent.edu");
        await Outbox.QueueAsync(pat, OutboxEmailKind.PasswordLink);
        await host.Users.SetLockoutEndDateAsync(pat, host.Clock.GetUtcNow().AddMinutes(10));

        await Processor.ProcessDueAsync();

        Assert.Single(host.Mail.Sent);
    }

    [Fact]
    public async Task A_row_that_cannot_be_prepared_is_retried_then_retired()
    {
        var pat = await host.AddUserAsync("pat@kent.edu");
        await Outbox.QueueAsync(pat, OutboxEmailKind.Invitation);
        using (var db = host.Factory.CreateDbContext())
        {
            db.Users.Single(x => x.Id == pat.Id).SecurityStamp = null;
            db.SaveChanges();
        }

        Assert.Equal(Now.AddMinutes(1), await Processor.ProcessDueAsync());
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(Now.AddMinutes(2), await Processor.ProcessDueAsync());
        host.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Null(await Processor.ProcessDueAsync());

        var row = Assert.Single(host.Outbox());
        Assert.Equal((OutboxEmailStatus.Failed, 3), (row.Status, row.Attempts));
        Assert.False(string.IsNullOrEmpty(row.LastError));
        Assert.Empty(host.Mail.Attempts);
    }

    [Fact]
    public async Task A_permanent_failure_is_not_retried()
    {
        await Outbox.QueueAsync(await host.AddUserAsync("pat@kent.edu"), OutboxEmailKind.Invitation);
        host.Mail.Results.Enqueue(MailSendResult.Failed("400 InvalidRecipient", permanent: true));

        Assert.Null(await Processor.ProcessDueAsync());

        var row = Assert.Single(host.Outbox());
        Assert.Equal((OutboxEmailStatus.Failed, 1), (row.Status, row.Attempts));
    }

    [Fact]
    public async Task A_long_error_is_clipped_to_fit_its_column()
    {
        await Outbox.QueueAsync(await host.AddUserAsync("pat@kent.edu"), OutboxEmailKind.Invitation);
        host.Mail.Results.Enqueue(MailSendResult.Failed(new string('x', 600), permanent: false));

        await Processor.ProcessDueAsync();

        Assert.Equal(500, Assert.Single(host.Outbox()).LastError!.Length);
    }

    [Fact]
    public async Task The_email_goes_to_the_accounts_current_address()
    {
        var pat = await host.AddUserAsync("pat@kent.edu");
        await Outbox.QueueAsync(pat, OutboxEmailKind.Invitation);
        await host.Users.SetEmailAsync(pat, "pat.observer@kent.edu");

        await Processor.ProcessDueAsync();

        Assert.Equal("pat.observer@kent.edu", Assert.Single(host.Mail.Sent).To);
    }

    [Fact]
    public async Task Queuing_while_email_is_off_is_refused()
    {
        using var off = new IdentityTestHost(emailOn: false);
        var pat = await off.AddUserAsync("pat@kent.edu");
        await Assert.ThrowsAsync<InvalidOperationException>(() => off.Get<EmailOutbox>().QueueAsync(pat, OutboxEmailKind.Invitation));
    }

    [Fact]
    public async Task Queueing_twice_for_one_user_leaves_one_pending_email()
    {
        var pat = await host.AddUserAsync("pat@kent.edu");

        Assert.True(await Outbox.QueueAsync(pat, OutboxEmailKind.Invitation));
        Assert.False(await Outbox.QueueAsync(pat, OutboxEmailKind.PasswordLink));

        Assert.Equal(OutboxEmailKind.Invitation, Assert.Single(host.Outbox()).Kind);
    }

    [Fact]
    public async Task The_backlog_says_how_many_wait_and_when_the_last_should_go()
    {
        for (var i = 1; i <= 12; i++)
        {
            await Outbox.QueueAsync(await host.AddUserAsync($"pa{i}@kent.edu"), OutboxEmailKind.Invitation);
        }

        var backlog = await Outbox.BacklogAsync();

        Assert.Equal((12, 10, (DateTime?)(Now.AddMinutes(60) + SendingLimits.Margin)), (backlog.Pending, backlog.PerHour, backlog.LastExpectedAt));
    }
}
