namespace TutorObservations.Web.Data.Mail;

public sealed record OutgoingEmail(string To, string Subject, string Html, string PlainText);

// What happened to one send. RetryAfter is set when the service said "slow down" (HTTP 429):
// not a failure, just try later. Permanent means retrying cannot help (a bad address, a sender
// that is not linked to the resource).
public sealed record MailSendResult(
    bool Succeeded,
    string? ProviderMessageId = null,
    string? Error = null,
    TimeSpan? RetryAfter = null,
    bool Permanent = false)
{
    public static MailSendResult Sent(string? providerMessageId) => new(true, providerMessageId);

    public static MailSendResult Throttled(TimeSpan? retryAfter) =>
        new(false, Error: "The email service asked to slow down", RetryAfter: retryAfter ?? TimeSpan.FromMinutes(1));

    public static MailSendResult Failed(string error, bool permanent) => new(false, Error: error, Permanent: permanent);
}

public interface IMailTransport
{
    Task<MailSendResult> SendAsync(OutgoingEmail email, CancellationToken ct);
}

// Development only (EmailOptions refuses it anywhere else): writes the email, link included, to the
// console instead of sending it, so the whole flow can be tried without an Azure resource.
public sealed class LogMailTransport(ILogger<LogMailTransport> logger) : IMailTransport
{
    public Task<MailSendResult> SendAsync(OutgoingEmail email, CancellationToken ct)
    {
        logger.LogInformation("Email to {To}: {Subject}\n{Body}", email.To, email.Subject, email.PlainText);
        return Task.FromResult(MailSendResult.Sent($"log-{Guid.NewGuid():N}"));
    }
}
