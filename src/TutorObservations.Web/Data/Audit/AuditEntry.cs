using System.ComponentModel.DataAnnotations;

namespace TutorObservations.Web.Data.Audit;

// One thing a user did, written when they did it. Append only: nothing in the app edits or
// deletes these rows. Who did it is stored as it was at the time (email and role), so the log
// still reads correctly after the account is renamed, given another role or removed.
public class AuditEntry
{
    public long AuditEntryId { get; set; }

    // UTC.
    public DateTime OccurredAt { get; set; }

    // The Identity user id; null for a failed sign-in with an unknown email and for the command line.
    [MaxLength(450)]
    public string? UserId { get; set; }

    // Email at the time, the email typed at a failed sign-in, or "command line".
    [MaxLength(256)]
    public string UserName { get; set; } = "";

    // PA, GA or DeptHead at the time.
    [MaxLength(20)]
    public string? Role { get; set; }

    // A code from AuditActions, for example "observation.claim".
    [MaxLength(60)]
    public string Action { get; set; } = "";

    public AuditOutcome Outcome { get; set; } = AuditOutcome.Succeeded;

    // What it was done to, for example "Observation" and "412".
    [MaxLength(40)]
    public string? EntityType { get; set; }

    [MaxLength(64)]
    public string? EntityId { get; set; }

    // One readable line, written at the time: "Released Parker, Emily, Fri 13 Nov 11:30 AM".
    [MaxLength(500)]
    public string Summary { get; set; } = "";

    // Small JSON object: changed fields (old and new), counts, a reason. Never passwords,
    // tokens, links or the written feedback of an observation form (see AuditDetails).
    public string? Details { get; set; }

    // Sign-in and other account events only.
    [MaxLength(45)]
    public string? IpAddress { get; set; }
}

public enum AuditOutcome
{
    Succeeded,
    // Turned down by a rule, with the reason the user saw.
    Refused,
    // Went wrong unexpectedly.
    Failed,
}
