using Azure.Communication.Email;

namespace TutorObservations.Web.Data.Mail;

public static class MailServiceCollectionExtensions
{
    // Registers email. Returns why email is off despite a provider being set, so Program.cs can log
    // it once the app is built. Misconfigured email turns email off; it never stops the site.
    public static IReadOnlyList<string> AddEmail(this WebApplicationBuilder builder)
    {
        var section = builder.Configuration.GetSection(EmailOptions.Section);
        var settings = section.Get<EmailOptions>() ?? new EmailOptions();
        var problems = settings.Problems(builder.Environment.IsDevelopment()).ToList();

        // Built here, not on first send, so a malformed connection string turns email off at startup.
        // The exception's message is never logged: it contains the connection string.
        EmailClient? client = null;
        if (settings.IsAcs && problems.Count == 0)
        {
            try
            {
                var clientOptions = new EmailClientOptions();
                // The outbox retries on its own schedule; SDK retries would hold one send for minutes.
                clientOptions.Retry.MaxRetries = 0;
                // A send is deliberately not cancellable, so this bounds it to fit the 30-second shutdown.
                clientOptions.Retry.NetworkTimeout = TimeSpan.FromSeconds(20);
                client = new EmailClient(settings.AcsConnectionString, clientOptions);
            }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException or UriFormatException or ArgumentException)
            {
                problems.Add("Email:AcsConnectionString is not a valid Azure Communication Services connection string");
            }
        }

        var on = settings.Enabled && problems.Count == 0;

        builder.Services.Configure<EmailOptions>(section);
        builder.Services.AddSingleton(new EmailFeature(on));
        builder.Services.AddSingleton<OutboxSignal>();
        builder.Services.AddScoped<EmailOutbox>();
        if (!on)
        {
            return problems;
        }

        if (client is not null)
        {
            builder.Services.AddSingleton(client);
            builder.Services.AddSingleton<IMailTransport, AcsMailTransport>();
        }
        else
        {
            builder.Services.AddSingleton<IMailTransport, LogMailTransport>();
        }

        builder.Services.AddScoped<EmailOutboxProcessor>();
        // One sender per running app. Safe while the Container App has max-replicas 1; with more,
        // two copies could send the same email.
        builder.Services.AddHostedService<EmailOutboxWorker>();
        return problems;
    }
}
