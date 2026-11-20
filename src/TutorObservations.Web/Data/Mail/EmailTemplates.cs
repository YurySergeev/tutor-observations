using System.Text.Encodings.Web;

namespace TutorObservations.Web.Data.Mail;

public sealed record RenderedEmail(string Subject, string Html, string PlainText);

// The emails the app sends, as plain C# so they are easy to test and to read in a review.
// Every email has a plain-text part too: some mail filters score HTML-only mail as spam.
public static class EmailTemplates
{
    public const string AppName = "Tutoring Observation Platform";

    private const string HowTo = "Open the link below, enter this email address and choose a password.";

    public static RenderedEmail Invitation(string displayName, string link, string expiry) => Render(
        $"Your {AppName} account",
        displayName,
        [$"An account has been made for you on the Kent State Academic Success Center's {AppName}.", HowTo],
        link,
        expiry);

    public static RenderedEmail PasswordLink(string displayName, string link, string expiry) => Render(
        $"Set a new password for the {AppName}",
        displayName,
        ["A Graduate Assistant or the Department Head made you a link to set a new password.", HowTo],
        link,
        expiry);

    private static RenderedEmail Render(string subject, string displayName, string[] paragraphs, string link, string expiry)
    {
        var hello = string.IsNullOrWhiteSpace(displayName) ? "Hello" : $"Hello {displayName.Trim()}";
        var footer = $"The link works once and expires in {expiry}. If you were not expecting this email, you can ignore it.";

        var text = $"{hello},\n\n{string.Join("\n\n", paragraphs)}\n\n{link}\n\n{footer}\n";

        var h = HtmlEncoder.Default;
        var html =
            $"<p>{h.Encode(hello)},</p>" +
            string.Concat(paragraphs.Select(p => $"<p>{h.Encode(p)}</p>")) +
            $"<p><a href=\"{h.Encode(link)}\">Set your password</a></p>" +
            $"<p style=\"color:#555;font-size:90%\">{h.Encode(footer)}</p>";

        return new RenderedEmail(subject, html, text);
    }
}
