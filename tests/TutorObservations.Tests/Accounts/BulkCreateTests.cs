using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Accounts;
using TutorObservations.Web.Data.Audit;
using TutorObservations.Web.Data.Mail;

namespace TutorObservations.Tests.Accounts;

public class BulkCreateTests : IDisposable
{
    private readonly IdentityTestHost host = new();

    public void Dispose()
    {
        host.Dispose();
        GC.SuppressFinalize(this);
    }

    private UserAccountService Accounts => host.Get<UserAccountService>();

    private const string List = """
        Jordan Lee, jlee@kent.edu, PA
        Sam Ortiz, sortiz@kent.edu, GA
        Pat Observer, pat@kent.edu, PA
        Bad Email, nope, PA
        """;

    [Fact]
    public async Task The_preview_flags_people_who_already_have_an_account_and_creates_nothing()
    {
        await host.AddUserAsync("pat@kent.edu");

        var preview = await Accounts.PreviewBulkAsync(List, Roles.ProgramAssistant);

        Assert.Null(preview.Error);
        Assert.Equal(2, preview.ReadyCount);
        Assert.Equal(["Already has an account"], preview.Rows[2].Problems);
        Assert.Equal(["Email is not valid"], preview.Rows[3].Problems);
        Assert.Null(await host.Users.FindByEmailAsync("jlee@kent.edu"));
    }

    [Fact]
    public async Task Creating_adds_the_ready_rows_skips_the_rest_and_emails_each_new_person()
    {
        await host.AddUserAsync("pat@kent.edu");

        var result = await Accounts.CreateBulkAsync(List, Roles.ProgramAssistant, emailInvitations: true);

        Assert.Null(result.Error);
        Assert.Equal(2, result.CreatedCount);
        Assert.Equal([true, true, false, false], result.Outcomes.Select(o => o.Created));
        Assert.Equal([true, true, false, false], result.Outcomes.Select(o => o.Emailed));
        Assert.Equal("Already has an account", result.Outcomes[2].Error);

        var sam = await host.Users.FindByEmailAsync("sortiz@kent.edu");
        Assert.NotNull(sam);
        Assert.Equal([Roles.GraduateAssistant], await host.Users.GetRolesAsync(sam));

        Assert.Equal(2, host.Outbox().Count(e => e.Kind == OutboxEmailKind.Invitation));

        var summary = Assert.Single(host.AuditEntries(), e => e.Action == AuditActions.UserBulkCreate);
        Assert.Equal(("Added 2 users in bulk, skipped 2", AuditOutcome.Succeeded), (summary.Summary, summary.Outcome));
        Assert.Equal(2, host.AuditEntries().Count(e => e.Action == AuditActions.UserCreate));
    }

    [Fact]
    public async Task Creating_without_emails_queues_none()
    {
        var result = await Accounts.CreateBulkAsync("Jordan Lee, jlee@kent.edu", Roles.ProgramAssistant, emailInvitations: false);
        Assert.Equal(1, result.CreatedCount);
        Assert.Empty(host.Outbox());
        var jordan = await host.Users.FindByEmailAsync("jlee@kent.edu");
        Assert.NotNull(jordan);
        Assert.Equal([Roles.ProgramAssistant], await host.Users.GetRolesAsync(jordan));
    }

    [Fact]
    public async Task A_row_that_was_ready_at_preview_but_has_an_account_by_create_is_skipped()
    {
        var preview = await Accounts.PreviewBulkAsync(List, Roles.ProgramAssistant);
        Assert.Equal(3, preview.ReadyCount);
        await host.AddUserAsync("pat@kent.edu");

        var result = await Accounts.CreateBulkAsync(List, Roles.ProgramAssistant, emailInvitations: true);

        Assert.Equal(2, result.CreatedCount);
        Assert.Equal("Already has an account", result.Outcomes[2].Error);
        Assert.False(result.Outcomes[2].Created);
    }

    [Fact]
    public async Task Running_the_same_list_twice_creates_nobody_the_second_time()
    {
        await Accounts.CreateBulkAsync(List, Roles.ProgramAssistant, emailInvitations: true);
        var queued = host.Outbox().Count;

        var second = await Accounts.CreateBulkAsync(List, Roles.ProgramAssistant, emailInvitations: true);

        Assert.Equal(0, second.CreatedCount);
        Assert.Equal(queued, host.Outbox().Count);
        var summaries = host.AuditEntries().Where(e => e.Action == AuditActions.UserBulkCreate).ToList();
        Assert.Equal(2, summaries.Count);
        Assert.Contains(summaries, e => e.Outcome == AuditOutcome.Refused);
    }

    // The failure is injected with a UserManager subclass (FailingUserManager in IdentityTestHost) that throws
    // from CreateAsync for chosen emails: no production seam is needed, and it throws where a database error would.
    [Fact]
    public async Task An_exception_part_way_stops_the_run_and_says_where()
    {
        host.FailCreateFor.Add("sortiz@kent.edu");
        const string three = """
            Jordan Lee, jlee@kent.edu, PA
            Sam Ortiz, sortiz@kent.edu, GA
            Pat Observer, pat@kent.edu, PA
            """;

        var result = await Accounts.CreateBulkAsync(three, Roles.ProgramAssistant, emailInvitations: true);

        Assert.NotNull(await host.Users.FindByEmailAsync("jlee@kent.edu"));
        Assert.Null(await host.Users.FindByEmailAsync("pat@kent.edu"));
        Assert.Equal([true, false, false], result.Outcomes.Select(o => o.Created));
        Assert.Equal([null, "Could not add (database error)", "Not tried"], result.Outcomes.Select(o => o.Error));
        Assert.StartsWith("Stopped at line 2 after adding 1.", result.Error);
        var summary = Assert.Single(host.AuditEntries(), e => e.Action == AuditActions.UserBulkCreate);
        Assert.Equal("Added 1 user in bulk, skipped 2", summary.Summary);
    }

    [Fact]
    public async Task Nothing_to_create_is_an_error_and_logs_nothing()
    {
        var result = await Accounts.CreateBulkAsync("", Roles.ProgramAssistant, emailInvitations: true);
        Assert.Equal("Paste at least one line: Name, Email, Role.", result.Error);
        Assert.Empty(result.Outcomes);
        Assert.Empty(host.AuditEntries());
    }

    [Fact]
    public void The_backlog_note_says_the_time_depends_on_the_site_staying_in_use()
    {
        var text = new OutboxBacklog(25, 10, new DateTime(2026, 11, 18, 20, 0, 0, DateTimeKind.Utc)).Describe(TimeZoneInfo.Utc);
        Assert.Equal("25 emails are waiting to be sent. At most 10 go out an hour: if the site stays in use, the last should go at about 8:00 PM."
            + " Emails only go out while the site is running; it starts again whenever someone opens it.", text);
    }
}
