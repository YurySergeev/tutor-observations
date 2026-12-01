using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TutorObservations.Web.Components.Account;

namespace TutorObservations.Tests.Accounts;

public class SignInRateLimitTests
{
    private static HttpContext Request(string method, string path, string address = "203.0.113.5")
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        context.Connection.RemoteIpAddress = IPAddress.Parse(address);
        return context;
    }

    private static RateLimiterOptions Options(int perMinute)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["SignIn:MaxPostsPerMinute"] = perMinute.ToString() })
            .Build();
        var services = new ServiceCollection().AddSignInRateLimit(config).BuildServiceProvider();
        return services.GetRequiredService<IOptions<RateLimiterOptions>>().Value;
    }

    [Theory]
    [InlineData("/Account/Login")]
    [InlineData("/account/login")]
    [InlineData("/Account/LoginWith2fa")]
    [InlineData("/Account/LoginWithRecoveryCode")]
    [InlineData("/Account/ResetPassword")]
    [InlineData("/Account/ForgotPassword")]
    [InlineData("/Account/PasskeyRequestOptions")]
    public void Posting_a_sign_in_form_is_limited(string path)
    {
        Assert.True(SignInRateLimit.Applies(Request("POST", path).Request));
    }

    [Theory]
    [InlineData("GET", "/Account/Login")]
    [InlineData("POST", "/Account/Logout")]
    [InlineData("POST", "/Account/Manage/ChangePassword")]
    [InlineData("POST", "/_blazor/negotiate")]
    public void Other_requests_are_not(string method, string path)
    {
        Assert.False(SignInRateLimit.Applies(Request(method, path).Request));
    }

    [Fact]
    public void One_address_is_stopped_after_the_limit_and_others_are_not()
    {
        var limiter = Options(perMinute: 3).GlobalLimiter!;

        var results = Enumerable.Range(0, 4)
            .Select(_ => limiter.AttemptAcquire(Request("POST", "/Account/Login")).IsAcquired)
            .ToArray();

        Assert.Equal([true, true, true, false], results);
        Assert.True(limiter.AttemptAcquire(Request("POST", "/Account/Login", "198.51.100.7")).IsAcquired);
        Assert.True(limiter.AttemptAcquire(Request("GET", "/Account/Login")).IsAcquired);
    }
}
