using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace TutorObservations.Web.Data.Audit;

// Who did something, as the log stores it.
public sealed record AuditActor(string? UserId, string UserName, string? Role)
{
    public const string AnonymousName = "anonymous";

    // The workbook import run with "dotnet run -- import".
    public static AuditActor CommandLine { get; } = new(null, "command line", null);

    // Someone not signed in; for a failed sign-in, the email they typed.
    public static AuditActor Anonymous(string? typedName = null) =>
        new(null, string.IsNullOrWhiteSpace(typedName) ? AnonymousName : typedName.Trim(), null);

    public static AuditActor From(ClaimsPrincipal? user)
    {
        if (user?.Identity?.IsAuthenticated != true)
        {
            return Anonymous();
        }

        var id = user.FindFirstValue(ClaimTypes.NameIdentifier);
        var name = user.Identity.Name ?? id ?? AnonymousName;
        // Highest role first, in case an account has more than one.
        var role = Roles.All.Reverse().FirstOrDefault(user.IsInRole);
        return new AuditActor(id, name, role);
    }
}

// The workbook import run from the command line, where nobody is signed in.
public sealed class CommandLineUser : ICurrentUser
{
    public Task<AuditActor> GetAsync() => Task.FromResult(AuditActor.CommandLine);

    public string? IpAddress => null;
}

public interface ICurrentUser
{
    Task<AuditActor> GetAsync();

    // The caller's address when there is a request behind the action (sign-in pages, downloads).
    string? IpAddress { get; }
}

// Interactive pages run in a circuit, where the user comes from the AuthenticationStateProvider and
// HttpContext is absent or out of date. Static pages (sign-in, Users) and minimal-API endpoints
// (sign-out, CSV downloads) have a current HttpContext, and there the provider may not be set up and
// throws. So: the provider first, the request second, anonymous last.
public sealed class CurrentUser(IHttpContextAccessor http, AuthenticationStateProvider auth) : ICurrentUser
{
    public async Task<AuditActor> GetAsync()
    {
        ClaimsPrincipal? user = null;
        try
        {
            user = (await auth.GetAuthenticationStateAsync()).User;
        }
        catch (InvalidOperationException)
        {
            // Outside a component: "GetAuthenticationStateAsync was called before SetAuthenticationState".
        }

        if (user?.Identity?.IsAuthenticated != true)
        {
            user = http.HttpContext?.User;
        }

        return AuditActor.From(user);
    }

    public string? IpAddress => http.HttpContext?.Connection.RemoteIpAddress?.ToString();
}
