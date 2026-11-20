namespace TutorObservations.Web.Data.Mail;

// The "Email" configuration section. With Provider empty, email is off and the Users page works as
// before: an admin copies the one-time link and sends it by hand.
public sealed class EmailOptions
{
    public const string Section = "Email";
    public const string ProviderAcs = "Acs";
    public const string ProviderLog = "Log";

    // "", "Acs" (Azure Communication Services) or "Log" (Development: write the email to the log).
    public string Provider { get; set; } = "";

    // A Container App secret when hosted; a user-secret locally. Never in a settings file.
    public string AcsConnectionString { get; set; } = "";

    // DoNotReply@<guid>.azurecomm.net for the Azure-managed domain.
    public string FromAddress { get; set; } = "";

    // The site's public address. Emails are sent from the background, where there is no request
    // to take the address from.
    public string AppBaseUrl { get; set; } = "";

    // Azure-managed domain: 5 a minute and 10 an hour per subscription, and that cannot be raised.
    // A verified custom domain starts at 30 and 100.
    public int MaxPerMinute { get; set; } = 5;
    public int MaxPerHour { get; set; } = 10;

    // Failures other than "slow down" are tried this many times, then marked failed.
    public int MaxAttempts { get; set; } = 5;

    public bool Enabled => !string.IsNullOrWhiteSpace(Provider);

    // Provider names are not case-sensitive: "acs" and "Acs" mean the same.
    public bool IsAcs => string.Equals(Provider?.Trim(), ProviderAcs, StringComparison.OrdinalIgnoreCase);
    public bool IsLog => string.Equals(Provider?.Trim(), ProviderLog, StringComparison.OrdinalIgnoreCase);

    // Why this configuration cannot send. Empty when it can, or when email is off.
    public IReadOnlyList<string> Problems(bool isDevelopment)
    {
        if (!Enabled)
        {
            return [];
        }

        var problems = new List<string>();
        if (!Uri.TryCreate(AppBaseUrl, UriKind.Absolute, out var site) || site.Scheme is not ("https" or "http") || site.Query.Length > 0 || site.Fragment.Length > 0)
        {
            problems.Add("Email:AppBaseUrl must be the site's full address, for example https://<app>.azurecontainerapps.io/");
        }
        else if (!isDevelopment && site.Scheme != "https")
        {
            problems.Add("Email:AppBaseUrl must use https outside Development");
        }

        if (IsAcs)
        {
            if (string.IsNullOrWhiteSpace(AcsConnectionString))
            {
                problems.Add("Email:AcsConnectionString is not set");
            }
            if (string.IsNullOrWhiteSpace(FromAddress))
            {
                problems.Add("Email:FromAddress is not set");
            }
        }
        else if (IsLog)
        {
            if (!isDevelopment)
            {
                problems.Add("Email:Provider=Log writes password links to the log, so it only runs in Development");
            }
        }
        else
        {
            problems.Add($"Email:Provider must be '{ProviderAcs}', '{ProviderLog}' or empty, not '{Provider}'");
        }

        if (MaxPerMinute < 1 || MaxPerHour < 1 || MaxAttempts < 1)
        {
            problems.Add("Email:MaxPerMinute, MaxPerHour and MaxAttempts must be at least 1");
        }
        return problems;
    }
}

// Whether email is on for this run: a provider is set and its settings have no problems.
public sealed record EmailFeature(bool On);
