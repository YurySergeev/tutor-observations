using TutorObservations.Web.Data.Mail;

namespace TutorObservations.Tests.Mail;

// Records what would have been sent. Queue Results to make the next sends fail or be throttled.
internal sealed class FakeMailTransport : IMailTransport
{
    public List<OutgoingEmail> Attempts { get; } = [];
    public List<OutgoingEmail> Sent { get; } = [];
    public Queue<MailSendResult> Results { get; } = new();

    // Runs inside SendAsync after the cancellation check, e.g. to cancel a token mid-send.
    public Action? OnSend { get; set; }

    public Task<MailSendResult> SendAsync(OutgoingEmail email, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        OnSend?.Invoke();
        Attempts.Add(email);
        var result = Results.Count > 0 ? Results.Dequeue() : MailSendResult.Sent($"op-{Attempts.Count}");
        if (result.Succeeded)
        {
            Sent.Add(email);
        }
        return Task.FromResult(result);
    }
}
