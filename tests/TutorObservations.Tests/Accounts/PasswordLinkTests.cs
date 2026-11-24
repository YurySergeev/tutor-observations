using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using TutorObservations.Web.Data.Accounts;

namespace TutorObservations.Tests.Accounts;

public class PasswordLinkTests
{
    [Theory]
    [InlineData("https://tutorobs.example/", "https://tutorobs.example/Account/ResetPassword?code=")]
    [InlineData("https://tutorobs.example", "https://tutorobs.example/Account/ResetPassword?code=")]
    [InlineData("https://tutorobs.example/app", "https://tutorobs.example/app/Account/ResetPassword?code=")]
    [InlineData("https://tutorobs.example/app/", "https://tutorobs.example/app/Account/ResetPassword?code=")]
    public void The_link_points_at_reset_password_and_carries_the_token_url_safe(string site, string expectedPrefix)
    {
        const string token = "CfDJ8+a/b==";
        var link = PasswordLink.Build(new Uri(site), token);

        Assert.StartsWith(expectedPrefix, link);
        var code = link[(link.IndexOf("code=", StringComparison.Ordinal) + 5)..];
        Assert.Equal(token, Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(code)));
    }

    [Theory]
    [InlineData(1, "1 day")]
    [InlineData(3, "3 days")]
    public void The_lifetime_reads_as_days(int days, string text) =>
        Assert.Equal(text, PasswordLink.ExpiryText(TimeSpan.FromDays(days)));

    [Fact]
    public void Part_days_round_down_and_never_below_one()
    {
        Assert.Equal("1 day", PasswordLink.ExpiryText(TimeSpan.FromHours(12)));
        Assert.Equal("1 day", PasswordLink.ExpiryText(TimeSpan.FromHours(36)));
    }
}
