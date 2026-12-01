using System.Text.RegularExpressions;

namespace TutorObservations.Web.Components;

// Browser security headers on every response.
//
// - The site can't be shown inside another site's frame (clickjacking): X-Frame-Options and the
//   CSP's frame-ancestors.
// - Files are used as the type the server says (nosniff), and other sites are only told our origin
//   when someone follows a link (Referrer-Policy).
// - The Content-Security-Policy limits where scripts, styles, connections and form posts may go.
//   Scripts and styles may be inline: Blazor writes an inline import map, Radzen sets inline
//   styles, and a few pages use onclick="..." handlers. So the policy is a backstop that keeps
//   everything on this site, not a ban on inline script.
public sealed partial class SecurityHeadersMiddleware(RequestDelegate next, bool isDevelopment)
{
    public Task InvokeAsync(HttpContext context)
    {
        var headers = context.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
        headers["Content-Security-Policy"] = ContentSecurityPolicy(context.Request.Host.Value, isDevelopment);
        return next(context);
    }

    // connect-src names this host for Blazor's websocket as well as 'self', which older browsers do
    // not apply to ws:// and wss://. In Development, dotnet watch's browser refresh also connects to
    // a websocket on another localhost port.
    public static string ContentSecurityPolicy(string? host, bool isDevelopment)
    {
        var connect = "'self'";
        if (host is not null && SafeHost().IsMatch(host))
        {
            connect += $" ws://{host} wss://{host}";
        }
        if (isDevelopment)
        {
            connect += " ws://localhost:* wss://localhost:* http://localhost:*";
        }

        return string.Join("; ",
            "default-src 'self'",
            "script-src 'self' 'unsafe-inline'",
            "style-src 'self' 'unsafe-inline'",
            "img-src 'self' data:",
            "font-src 'self' data:",
            $"connect-src {connect}",
            "frame-ancestors 'none'",
            "base-uri 'self'",
            "form-action 'self'",
            "object-src 'none'");
    }

    // A host name or address with an optional port; anything else (it comes from the request) is left out.
    [GeneratedRegex(@"^[A-Za-z0-9.\-\[\]:]+$")]
    private static partial Regex SafeHost();
}
