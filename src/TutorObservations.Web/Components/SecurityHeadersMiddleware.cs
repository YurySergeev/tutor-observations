using System.Text.RegularExpressions;

namespace TutorObservations.Web.Components;

// Security headers on every response: no framing (X-Frame-Options, frame-ancestors), nosniff,
// Referrer-Policy, and a CSP that keeps scripts, styles, connections and form posts on this site.
// Inline script and style are allowed (Blazor's import map, Radzen styles, a few onclick handlers),
// so the CSP is a backstop, not an inline ban.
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

    // This host is listed for Blazor's websocket since older browsers don't apply 'self' to ws/wss.
    // In Development, dotnet watch's browser refresh uses a websocket on another localhost port.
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
