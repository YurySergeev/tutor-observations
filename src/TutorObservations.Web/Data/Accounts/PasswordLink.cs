using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace TutorObservations.Web.Data.Accounts;

// The one-time "set your password" link: /Account/ResetPassword?code=<token, base64url>.
// ResetPassword.razor decodes it. The link is a password: it is shown or emailed, never stored or logged.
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
        // Whole days, rounded down so the email never promises more than the token allows (Identity:PasswordLinkDays is whole days anyway).
        var days = Math.Max(1, (int)Math.Floor(lifespan.TotalDays));
        return days == 1 ? "1 day" : $"{days} days";
    }
}
