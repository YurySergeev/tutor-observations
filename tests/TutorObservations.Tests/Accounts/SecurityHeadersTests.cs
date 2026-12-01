using Microsoft.AspNetCore.Http;
using TutorObservations.Web.Components;

namespace TutorObservations.Tests.Accounts;

public class SecurityHeadersTests
{
    private static async Task<IHeaderDictionary> HeadersFor(string host, bool isDevelopment = false)
    {
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString(host);
        await new SecurityHeadersMiddleware(_ => Task.CompletedTask, isDevelopment).InvokeAsync(context);
        return context.Response.Headers;
    }

    [Fact]
    public async Task Every_response_refuses_framing_and_sniffing()
    {
        var headers = await HeadersFor("tutorobs.example.net");

        Assert.Equal("DENY", headers["X-Frame-Options"]);
        Assert.Equal("nosniff", headers["X-Content-Type-Options"]);
        Assert.Equal("strict-origin-when-cross-origin", headers["Referrer-Policy"]);
        var csp = headers["Content-Security-Policy"].ToString();
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.Contains("object-src 'none'", csp);
        Assert.Contains("form-action 'self'", csp);
    }

    [Fact]
    public void Blazors_websocket_may_connect_back_to_this_host_only()
    {
        var csp = SecurityHeadersMiddleware.ContentSecurityPolicy("tutorobs.example.net", isDevelopment: false);

        Assert.Contains("connect-src 'self' ws://tutorobs.example.net wss://tutorobs.example.net;", csp);
        Assert.DoesNotContain("localhost", csp);
    }

    [Fact]
    public void Development_also_allows_the_dotnet_watch_refresh_socket()
    {
        Assert.Contains("ws://localhost:*", SecurityHeadersMiddleware.ContentSecurityPolicy("localhost:5128", isDevelopment: true));
    }

    [Fact]
    public void A_host_that_could_add_its_own_directives_is_left_out()
    {
        var csp = SecurityHeadersMiddleware.ContentSecurityPolicy("evil.example; script-src *", isDevelopment: false);

        Assert.Contains("connect-src 'self';", csp);
        Assert.DoesNotContain("evil", csp);
    }
}
