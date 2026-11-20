using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TutorObservations.Web.Data.Mail;

namespace TutorObservations.Tests.Mail;

public class AddEmailTests
{
    private static (IReadOnlyList<string> Problems, WebApplication App, IServiceCollection Services) Build(string provider, string connectionString)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Email:Provider"] = provider,
            ["Email:AcsConnectionString"] = connectionString,
            ["Email:FromAddress"] = "DoNotReply@abc.azurecomm.net",
            ["Email:AppBaseUrl"] = "https://tutorobs.example/",
        });
        var problems = builder.AddEmail();
        return (problems, builder.Build(), builder.Services);
    }

    [Fact]
    public void A_malformed_acs_connection_string_turns_email_off_without_leaking_it()
    {
        const string bad = "garbage-secret-value";
        var (problems, app, services) = Build("Acs", bad);

        Assert.False(app.Services.GetRequiredService<EmailFeature>().On);
        Assert.Contains(problems, p => p.Contains("not a valid Azure Communication Services connection string"));
        Assert.DoesNotContain(problems, p => p.Contains(bad));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IMailTransport));
        Assert.DoesNotContain(services, d => d.ImplementationType == typeof(EmailOutboxWorker));
    }

    [Fact]
    public void A_valid_acs_connection_string_turns_email_on()
    {
        var (problems, app, services) = Build("acs", "endpoint=https://x.communication.azure.com/;accesskey=YWJj");

        Assert.Empty(problems);
        Assert.True(app.Services.GetRequiredService<EmailFeature>().On);
        Assert.Contains(services, d => d.ServiceType == typeof(IMailTransport));
        Assert.Contains(services, d => d.ImplementationType == typeof(EmailOutboxWorker));
    }
}
