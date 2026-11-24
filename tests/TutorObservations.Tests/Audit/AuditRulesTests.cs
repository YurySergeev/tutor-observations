using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Audit;

namespace TutorObservations.Tests.Audit;

public class AuditDetailsTests
{
    [Fact]
    public void Ordinary_fields_are_kept()
    {
        Assert.Equal("""{"Course":"MATH 12002","CourseCode":"12002","Count":3}""",
            AuditDetails.Serialize(new { Course = "MATH 12002", CourseCode = "12002", Count = 3 }));
    }

    [Theory]
    [InlineData("Password")]
    [InlineData("NewPassword")]
    [InlineData("ResetToken")]
    [InlineData("ClientSecret")]
    [InlineData("ResetLink")]
    [InlineData("RecoveryCode")]
    [InlineData("AuthenticatorKey")]
    [InlineData("DidWell")]
    [InlineData("CouldImprove")]
    [InlineData("Goal")]
    [InlineData("ActionStep1")]
    [InlineData("ActionStep2")]
    [InlineData("Summary")]
    public void Secrets_and_form_feedback_are_never_stored(string name) =>
        Assert.True(AuditDetails.IsForbidden(name));

    [Fact]
    public void Forbidden_fields_are_removed_at_every_level()
    {
        var json = AuditDetails.Serialize(new
        {
            Observation = 41,
            Form = new { Status = "Submitted", DidWell = "Clear explanations", Scores = new[] { new { Category = "Rapport", Goal = "x" } } },
            Password = "hunter2",
        });

        Assert.Equal("""{"Observation":41,"Form":{"Status":"Submitted","Scores":[{"Category":"Rapport"}]}}""", json);
    }

    [Fact]
    public void Stored_details_read_as_lines_with_changes_shown_old_to_new()
    {
        var json = AuditDetails.Serialize(new Dictionary<string, object?>
        {
            ["Status"] = new { From = "Returning", To = "New" },
            ["Observer"] = new { To = "SS" },
            ["Rows"] = 4,
            ["Replaced"] = true,
            ["Semester"] = "Fall 2026",
            ["Counts"] = new { Added = 2, Updated = 1 },
        });

        Assert.Equal(
        [
            ("Status", "Returning → New"),
            ("Observer", "(none) → SS"),
            ("Rows", "4"),
            ("Replaced", "true"),
            ("Semester", "Fall 2026"),
            ("Counts", """{"Added":2,"Updated":1}"""),
        ], AuditDetails.Describe(json));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void No_details_read_as_no_lines(string? json) => Assert.Empty(AuditDetails.Describe(json));

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    public void Details_that_are_not_an_object_are_shown_as_they_are(string json) =>
        Assert.Equal([("Details", json)], AuditDetails.Describe(json));

    [Fact]
    public void Nothing_to_store_gives_no_details()
    {
        Assert.Null(AuditDetails.Serialize(null));
        Assert.Null(AuditDetails.Serialize(new { }));
        Assert.Null(AuditDetails.Serialize(new { Token = "abc" }));
        // Only objects: a bare value has no field name to say what it is.
        Assert.Null(AuditDetails.Serialize("just text"));
    }
}

public class AuditActionsTests
{
    [Fact]
    public void Every_action_has_a_unique_code_an_area_and_a_label()
    {
        Assert.Equal(AuditActions.All.Count, AuditActions.All.Select(a => a.Code).Distinct().Count());
        Assert.All(AuditActions.All, a =>
        {
            Assert.Contains('.', a.Code);
            Assert.False(string.IsNullOrWhiteSpace(a.Area));
            Assert.False(string.IsNullOrWhiteSpace(a.Label));
        });
    }

    [Fact]
    public void Every_constant_is_in_the_catalogue()
    {
        var constants = typeof(AuditActions).GetFields()
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!);

        Assert.All(constants, code => Assert.True(AuditActions.IsKnown(code), code));
    }

    [Fact]
    public void Only_account_actions_are_account_actions()
    {
        Assert.True(AuditActions.IsAccountAction(AuditActions.SignIn));
        Assert.True(AuditActions.IsAccountAction(AuditActions.PasswordChanged));
        Assert.False(AuditActions.IsAccountAction(AuditActions.UserLock));
        Assert.False(AuditActions.IsAccountAction(AuditActions.ObservationClaim));
    }

    [Fact]
    public void An_unknown_code_is_shown_as_itself()
    {
        Assert.Equal("Claimed an appointment", AuditActions.Label(AuditActions.ObservationClaim));
        Assert.Equal("old.action", AuditActions.Label("old.action"));
    }

    [Fact]
    public void Areas_group_the_actions()
    {
        Assert.Equal(
            [AuditActions.ObservationClaim, AuditActions.ObservationRelease, AuditActions.ObservationAppointmentCancelled,
             AuditActions.ObservationReassign, AuditActions.ObservationComplete, AuditActions.ObservationNoShow,
             AuditActions.ObservationUndo],
            AuditActions.InArea("Scheduling"));
        Assert.Contains("Account", AuditActions.Areas);
    }
}

public class CurrentUserTests
{
    private static ClaimsPrincipal SignedIn(string id, string email, params string[] roles)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, id), new(ClaimTypes.Name, email) };
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"));
    }

    private sealed class CircuitProvider(ClaimsPrincipal? user) : AuthenticationStateProvider
    {
        // Null: used outside a component, where the real provider throws.
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => user is null
            ? throw new InvalidOperationException("GetAuthenticationStateAsync was called before SetAuthenticationState.")
            : Task.FromResult(new AuthenticationState(user));
    }

    private static IHttpContextAccessor Request(ClaimsPrincipal? user, string? ip = null)
    {
        var context = new DefaultHttpContext();
        if (user is not null) context.User = user;
        if (ip is not null) context.Connection.RemoteIpAddress = System.Net.IPAddress.Parse(ip);
        return new HttpContextAccessor { HttpContext = context };
    }

    [Fact]
    public async Task On_an_interactive_page_the_user_comes_from_the_circuit()
    {
        var current = new CurrentUser(new HttpContextAccessor(), new CircuitProvider(SignedIn("u1", "pa@example.com", Roles.ProgramAssistant)));

        Assert.Equal(new AuditActor("u1", "pa@example.com", Roles.ProgramAssistant), await current.GetAsync());
        Assert.Null(current.IpAddress);
    }

    [Fact]
    public async Task On_an_endpoint_the_user_comes_from_the_request()
    {
        var current = new CurrentUser(Request(SignedIn("u2", "ga@example.com", Roles.GraduateAssistant), "198.51.100.4"), new CircuitProvider(null));

        Assert.Equal(new AuditActor("u2", "ga@example.com", Roles.GraduateAssistant), await current.GetAsync());
        Assert.Equal("198.51.100.4", current.IpAddress);
    }

    [Fact]
    public async Task On_a_static_page_before_sign_in_the_circuit_is_anonymous_and_the_request_decides()
    {
        var current = new CurrentUser(Request(SignedIn("u3", "head@example.com", Roles.DepartmentHead)), new CircuitProvider(new ClaimsPrincipal(new ClaimsIdentity())));

        Assert.Equal("head@example.com", (await current.GetAsync()).UserName);
    }

    [Fact]
    public async Task Nobody_signed_in_anywhere_is_anonymous()
    {
        var current = new CurrentUser(Request(null), new CircuitProvider(null));

        Assert.Equal(AuditActor.Anonymous(), await current.GetAsync());
    }

    [Fact]
    public void The_highest_role_is_recorded()
    {
        var actor = AuditActor.From(SignedIn("u4", "both@example.com", Roles.ProgramAssistant, Roles.DepartmentHead));

        Assert.Equal(Roles.DepartmentHead, actor.Role);
    }
}
