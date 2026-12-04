using System.Threading.RateLimiting;

namespace TutorObservations.Web.Components.Account;

// Per-address limit on posting the sign-in forms. Lockout stops guessing one account; this slows
// trying one password on many accounts, or keeping someone locked out on purpose.
// Generous because a campus network shares addresses (SignIn:MaxPostsPerMinute, default 20).
// Hosted, the address comes from X-Forwarded-For (see Program.cs).
public static class SignInRateLimit
{
    public const int DefaultMaxPostsPerMinute = 20;

    // The forms that check a password, a code or a passkey, or start a password reset.
    private static readonly string[] Paths =
    [
        "/Account/Login",
        "/Account/LoginWith2fa",
        "/Account/LoginWithRecoveryCode",
        "/Account/ForgotPassword",
        "/Account/ResetPassword",
        "/Account/PasskeyRequestOptions",
    ];

    public static bool Applies(HttpRequest request) =>
        HttpMethods.IsPost(request.Method)
        && Paths.Any(p => request.Path.Equals(p, StringComparison.OrdinalIgnoreCase));

    public static IServiceCollection AddSignInRateLimit(this IServiceCollection services, IConfiguration config)
    {
        var perMinute = config.GetValue("SignIn:MaxPostsPerMinute", DefaultMaxPostsPerMinute);
        return services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                Applies(context.Request)
                    ? RateLimitPartition.GetFixedWindowLimiter(
                        "sign-in:" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                        _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })
                    : RateLimitPartition.GetNoLimiter(""));
            options.OnRejected = async (rejected, ct) =>
            {
                var http = rejected.HttpContext;
                http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SignInRateLimit))
                    .LogWarning("Sign-in rate limit reached on {Path} from {Address}", http.Request.Path, http.Connection.RemoteIpAddress);
                http.Response.ContentType = "text/plain; charset=utf-8";
                await http.Response.WriteAsync(
                    "Too many sign-in attempts from your network. Wait a minute, then go back and try again.", ct);
            };
        });
    }
}
