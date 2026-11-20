using TutorObservations.Web.Data.Mail;

namespace TutorObservations.Tests.Mail;

public class EmailTemplatesTests
{
    private const string Link = "https://tutorobs.example/Account/ResetPassword?code=abc_-123";

    [Fact]
    public void The_invitation_names_the_person_and_carries_the_link_in_both_parts()
    {
        var email = EmailTemplates.Invitation("Pat Observer", Link, "3 days");

        Assert.Equal("Your Tutoring Observation Platform account", email.Subject);
        Assert.Contains("Hello Pat Observer", email.PlainText);
        Assert.Contains(Link, email.PlainText);
        Assert.Contains("expires in 3 days", email.PlainText);
        Assert.Contains($"href=\"{Link}\"", email.Html);
        Assert.Contains("Set your password", email.Html);
    }

    [Fact]
    public void A_password_link_email_has_its_own_subject()
    {
        var email = EmailTemplates.PasswordLink("Pat Observer", Link, "1 day");
        Assert.Equal("Set a new password for the Tutoring Observation Platform", email.Subject);
        Assert.Contains(Link, email.PlainText);
        Assert.Contains("expires in 1 day", email.PlainText);
        Assert.Contains($"href=\"{Link}\"", email.Html);
    }

    [Fact]
    public void Names_are_html_encoded()
    {
        var email = EmailTemplates.Invitation("<b>Pat</b>", Link, "3 days");
        Assert.DoesNotContain("<b>Pat", email.Html);
        Assert.Contains("&lt;b&gt;Pat", email.Html);
    }

    [Fact]
    public void A_blank_name_still_reads_well() =>
        Assert.StartsWith("Hello,", EmailTemplates.Invitation(" ", Link, "3 days").PlainText);
}
