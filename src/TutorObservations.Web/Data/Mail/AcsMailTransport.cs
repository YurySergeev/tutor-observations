using System.Globalization;
using Azure;
using Azure.Communication.Email;
using Microsoft.Extensions.Options;

namespace TutorObservations.Web.Data.Mail;

// Azure Communication Services Email. The EmailClient is built with retries off
// (MailServiceCollectionExtensions): the outbox decides when to try again.
//
// Every outcome comes back as a MailSendResult; only the caller's own cancellation is thrown. If a
// send threw, the outbox could not record the attempt, so a failing email would be retried forever
// and never count against the sending limits.
public sealed class AcsMailTransport(EmailClient client, IOptions<EmailOptions> options, ILogger<AcsMailTransport> logger)
    : IMailTransport
{
    public async Task<MailSendResult> SendAsync(OutgoingEmail email, CancellationToken ct)
    {
        try
        {
            var message = new EmailMessage(
                senderAddress: options.Value.FromAddress,
                recipientAddress: email.To,
                content: new EmailContent(email.Subject) { Html = email.Html, PlainText = email.PlainText });

            // Started, not Completed: Completed polls "Get Email Status", which has its own, smaller
            // limit (10 a minute, 20 an hour on the Azure-managed domain).
            var operation = await client.SendAsync(WaitUntil.Started, message, ct);
            return MailSendResult.Sent(operation.Id);
        }
        catch (RequestFailedException ex) when (ex.Status == 429)
        {
            return MailSendResult.Throttled(RetryAfter(ex));
        }
        catch (RequestFailedException ex)
        {
            if (ex.Status is 401 or 403 or 404)
            {
                // Every email will fail the same way until the settings are fixed.
                logger.LogError("Email is misconfigured (check the connection string and sender address): {Status} {Code}",
                    ex.Status, ex.ErrorCode);
            }
            else
            {
                logger.LogWarning("The email service refused a send: {Status} {Code}", ex.Status, ex.ErrorCode);
            }

            // Status 0 is a network failure. Other 4xx: the request itself is wrong (408 is a timeout,
            // worth another try); 5xx and network errors: worth another try.
            var error = ex.Status == 0 ? "Network error" : $"{ex.Status} {ex.ErrorCode}".Trim();
            return MailSendResult.Failed(error, permanent: ex.Status is >= 400 and < 500 and not 408);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The SDK's own network timeout (a TaskCanceledException not caused by ct) or something
            // unexpected. The type only: a message could carry the email's content into the logs.
            logger.LogWarning("Sending an email failed: {Type}", ex.GetType().Name);
            return MailSendResult.Failed(ex.GetType().Name, permanent: ex is ArgumentException);
        }
    }

    // Seconds, kept between 1 second and 1 hour so a bad header cannot mean "now" or "never".
    private static TimeSpan? RetryAfter(RequestFailedException ex) =>
        ex.GetRawResponse()?.Headers.TryGetValue("Retry-After", out var value) == true
        && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
            ? TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 3600))
            : null;
}
