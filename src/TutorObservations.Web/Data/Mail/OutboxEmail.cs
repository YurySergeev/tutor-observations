using System.ComponentModel.DataAnnotations;

namespace TutorObservations.Web.Data.Mail;

public enum OutboxEmailKind
{
    Invitation,
    PasswordLink,
}

public enum OutboxEmailStatus
{
    Pending,
    Sent,
    Failed,
}

// One email waiting to be sent, or the record of one that was. It holds no link: the one-time
// password link is made when the email is sent (EmailOutboxProcessor), so nothing password-like is
// ever stored. All times are UTC.
public class OutboxEmail
{
    public int OutboxEmailId { get; set; }

    public OutboxEmailKind Kind { get; set; }
    public OutboxEmailStatus Status { get; set; }

    [MaxLength(450)]
    public string UserId { get; set; } = "";
    public ApplicationUser? User { get; set; }

    // The address when queued, then at each attempt (it is re-read from the account before sending).
    [MaxLength(256)]
    public string ToAddress { get; set; } = "";

    // Who asked for it (the admin's user name).
    [MaxLength(256)]
    public string RequestedBy { get; set; } = "";

    public DateTime CreatedAt { get; set; }
    public DateTime NextAttemptAt { get; set; }

    // Counted against the sending limits (SendingLimits).
    public DateTime? LastAttemptAt { get; set; }
    public DateTime? SentAt { get; set; }
    public int Attempts { get; set; }

    // Why the last attempt failed, as the service said it. Never the email body.
    [MaxLength(500)]
    public string? LastError { get; set; }

    // The ACS operation id, for tracing a message with Microsoft support.
    [MaxLength(100)]
    public string? ProviderMessageId { get; set; }
}
