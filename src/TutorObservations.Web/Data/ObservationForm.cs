using System.ComponentModel.DataAnnotations;

namespace TutorObservations.Web.Data;

// The filled-in ASC observation form for one observation (0..1 per observation, as in the class diagram).
// Submitting it marks the observation Completed.
public class ObservationForm
{
    public int Id { get; set; }

    public int ObservationId { get; set; }
    public Observation Observation { get; set; } = null!;

    public string? ObserverId { get; set; }      // logged-in user who filled it in
    [MaxLength(256)]
    public string? ObserverName { get; set; }

    public DateTime? ObservedAt { get; set; }    // date + time
    [MaxLength(100)]
    public string Subject { get; set; } = "";
    [MaxLength(100)]
    public string Location { get; set; } = "";
    public int? StudentCount { get; set; }
    public bool NametagWorn { get; set; }

    public string Summary { get; set; } = "";    // session notes / timeline

    [MaxLength(20)]
    public string Status { get; set; } = FormStatus.Draft;

    // A new value on every save. A save from a page that loaded an older value is refused, so two
    // people editing the same form can't silently overwrite each other (TrackingService.SaveFormAsync).
    [ConcurrencyCheck]
    public Guid Version { get; set; }

    // Post observation meeting
    public DateTime? PostMeetingDate { get; set; }
    public string DidWell { get; set; } = "";
    public string CouldImprove { get; set; } = "";
    public string Goal { get; set; } = "";
    public string ActionStep1 { get; set; } = "";
    public string ActionStep2 { get; set; } = "";

    public List<EvalScore> Scores { get; set; } = [];

    // Session task checklist ("Did the tutor ...?"), questions from RubricData.Tasks.
    public List<TaskAnswer> Tasks { get; set; } = [];
}

public static class FormStatus
{
    public const string Draft = "Draft";
    public const string Submitted = "Submitted";
}

// One rubric row: a category and a rating from 1 to 4.
public class EvalScore
{
    public int Id { get; set; }
    public int ObservationFormId { get; set; }
    public ObservationForm? ObservationForm { get; set; }

    [MaxLength(100)]
    public string Category { get; set; } = "";
    public int? Rating { get; set; }             // 4 = Exceeds ... 1 = Needs to further develop (assumed)
}

// One session task answer.
public class TaskAnswer
{
    public int Id { get; set; }
    public int ObservationFormId { get; set; }
    public ObservationForm? ObservationForm { get; set; }
    public string Question { get; set; } = "";
    [MaxLength(10)]
    public string? Answer { get; set; }   // "Yes", "No", "N/A"
}
