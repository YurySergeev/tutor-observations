using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace TutorObservations.Web.Data.Accounts;

// The one-time "set your password" link: /Account/ResetPassword?code=<token, base64url>.
// ResetPassword.razor decodes it. Treat it like a password: shown or emailed, never stored or logged.
public static class PasswordLink
{
    public static string Build(Uri site, string token)
    {
        var root = site.AbsoluteUri.EndsWith('/') ? site : new Uri(site.AbsoluteUri + "/");
        var code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
        return new Uri(root, "Account/ResetPassword").AbsoluteUri + "?code=" + code;
    }

    public static string ExpiryText(TimeSpan lifespan)
    {
        // Rounded down so the email never promises more time than the token has.
        var days = Math.Max(1, (int)Math.Floor(lifespan.TotalDays));
        return days == 1 ? "1 day" : $"{days} days";
    }
}
