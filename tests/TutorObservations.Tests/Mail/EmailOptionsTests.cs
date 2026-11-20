using TutorObservations.Web.Data.Mail;

namespace TutorObservations.Tests.Mail;

public class EmailOptionsTests
{
    private static EmailOptions Acs() => new()
    {
        Provider = EmailOptions.ProviderAcs,
        AcsConnectionString = "endpoint=https://x.communication.azure.com/;accesskey=abc",
        FromAddress = "DoNotReply@abc.azurecomm.net",
        AppBaseUrl = "https://tutorobs.example/",
    };

    [Fact]
    public void No_provider_means_email_is_off_and_nothing_is_wrong()
    {
        var options = new EmailOptions();
        Assert.False(options.Enabled);
        Assert.Empty(options.Problems(isDevelopment: false));
    }

    [Theory]
    [InlineData("acs", false)]
    [InlineData("ACS", false)]
    [InlineData("log", true)]
    [InlineData("LOG", true)]
    public void Provider_names_are_not_case_sensitive(string provider, bool isLog)
    {
        var options = Acs();
        options.Provider = provider;
        Assert.Empty(options.Problems(isDevelopment: true));
        Assert.Equal(isLog, options.IsLog);
        Assert.Equal(!isLog, options.IsAcs);
    }

    [Fact]
    public void A_complete_acs_setup_has_no_problems() =>
        Assert.Empty(Acs().Problems(isDevelopment: false));

    [Fact]
    public void Acs_needs_a_connection_string_and_a_sender()
    {
        var options = Acs();
        options.AcsConnectionString = "";
        options.FromAddress = " ";
        var problems = options.Problems(isDevelopment: false);
        Assert.Contains(problems, p => p.Contains("AcsConnectionString"));
        Assert.Contains(problems, p => p.Contains("FromAddress"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("tutorobs.example")]
    [InlineData("ftp://tutorobs.example/")]
    [InlineData("http://tutorobs.example/")] // http only in Development
    [InlineData("https://tutorobs.example/?x=1")]
    [InlineData("https://tutorobs.example/#top")]
    public void The_site_address_must_be_a_full_https_address(string url)
    {
        var options = Acs();
        options.AppBaseUrl = url;
        Assert.Contains(options.Problems(isDevelopment: false), p => p.Contains("AppBaseUrl"));
    }

    [Fact]
    public void The_log_provider_writes_links_to_the_log_so_it_only_runs_in_development()
    {
        var options = new EmailOptions { Provider = EmailOptions.ProviderLog, AppBaseUrl = "http://localhost:5128/" };
        Assert.Empty(options.Problems(isDevelopment: true));
        Assert.Contains(options.Problems(isDevelopment: false), p => p.Contains("Development"));
    }

    [Fact]
    public void Limits_below_one_are_a_problem()
    {
        var options = Acs();
        options.MaxPerHour = 0;
        Assert.Contains(options.Problems(isDevelopment: false), p => p.Contains("MaxPerHour"));
    }

    [Fact]
    public void An_unknown_provider_is_a_problem()
    {
        var options = Acs();
        options.Provider = "Smtp";
        Assert.Contains(options.Problems(isDevelopment: false), p => p.Contains("'Smtp'"));
    }
}
