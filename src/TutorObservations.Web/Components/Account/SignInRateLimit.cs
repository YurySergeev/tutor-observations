using System.Threading.RateLimiting;

namespace TutorObservations.Web.Components.Account;

// Limits how often one network address can post the sign-in forms. Lockout (5 tries, 15 minutes)
// already stops guessing one account's password; this slows trying a common password on many
// accounts, and keeping a known account (say the Dept Head's) locked out on purpose.
//
// The limit is per address, and a campus network can put many people behind one address, so it is
// generous: SignIn:MaxPostsPerMinute, 20 by default. Hosted, the address is the browser's, from the
// X-Forwarded-For header that UseForwardedHeaders reads (see Program.cs).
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
