using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace TutorObservations.Web.Data;

// A submitted form as it was just before someone changed it. A correction never erases what the
// evaluation said: each change keeps the version it replaced. Like the form itself, the content is
// shown only on the form page, never in reports or the audit log.
public class ObservationFormRevision
{
    public int Id { get; set; }

    public int ObservationFormId { get; set; }
    public ObservationForm ObservationForm { get; set; } = null!;

    // When the change that replaced this version was saved, and by whom.
    public DateTime ReplacedAt { get; set; }
    public string? ReplacedByUserId { get; set; }
    [MaxLength(256)]
    public string? ReplacedByName { get; set; }

    // The form's content before the change, as JSON (FormSnapshot).
    public string Snapshot { get; set; } = "";
}

public sealed record ScoreSnapshot(string Category, int? Rating);
public sealed record TaskSnapshot(string Question, string? Answer);

// Everything a person fills in on the form, in one value that can be stored and compared.
public sealed record FormSnapshot(
    string? ObserverName,
    DateTime? ObservedAt,
    string Subject,
    string Location,
    string? MeetingType,
    int? StudentCount,
    bool NametagWorn,
    string Summary,
    IReadOnlyList<TaskSnapshot> Tasks,
    IReadOnlyList<ScoreSnapshot> Scores,
    DateTime? PostMeetingDate,
    string DidWell,
    string CouldImprove,
    string Goal,
    string ActionStep1,
    string ActionStep2)
{
    public static FormSnapshot Of(ObservationForm form, MeetingType? meetingType) => new(
        form.ObserverName, form.ObservedAt, form.Subject, form.Location, MeetingTypeLabel(meetingType),
        form.StudentCount, form.NametagWorn, form.Summary,
        form.Tasks.OrderBy(t => Array.IndexOf(RubricData.Tasks, t.Question)).Select(t => new TaskSnapshot(t.Question, t.Answer)).ToList(),
        form.Scores.OrderBy(s => Array.FindIndex(RubricData.Rows, r => r.Category == s.Category)).Select(s => new ScoreSnapshot(s.Category, s.Rating)).ToList(),
        form.PostMeetingDate, form.DidWell, form.CouldImprove, form.Goal, form.ActionStep1, form.ActionStep2);

    public string ToJson() => JsonSerializer.Serialize(this);

    public static FormSnapshot FromJson(string json) => JsonSerializer.Deserialize<FormSnapshot>(json)!;

    public static string MeetingTypeLabel(MeetingType? type) => type switch
    {
        Data.MeetingType.InPerson => "In person",
        Data.MeetingType.Virtual => "Virtual",
        _ => "",
    };

    public static string RatingLabel(int? rating) => rating switch
    {
        4 => "Exceeds",
        3 => "Meets",
        2 => "Approaching",
        1 => "Needs to further develop",
        _ => "Not rated",
    };

    // The names of the fields that differ in `after`, in the order the form shows them. Names only:
    // safe for the audit log, which never holds the written feedback.
    public IReadOnlyList<string> ChangedFields(FormSnapshot after)
    {
        var changed = new List<string>();
        void Check(string name, object? before, object? now)
        {
            if (!Equals(before, now)) changed.Add(name);
        }

        Check("Observer name", ObserverName, after.ObserverName);
        Check("Date and time", ObservedAt, after.ObservedAt);
        Check("Subject", Subject, after.Subject);
        Check("Location", Location, after.Location);
        Check("Meeting type", MeetingType, after.MeetingType);
        Check("Number of students", StudentCount, after.StudentCount);
        Check("Nametag", NametagWorn, after.NametagWorn);
        Check("Session summary", Summary, after.Summary);
        foreach (var task in Tasks.Concat(after.Tasks).Select(t => t.Question).Distinct())
        {
            Check($"Task: {task}", Tasks.FirstOrDefault(t => t.Question == task)?.Answer,
                after.Tasks.FirstOrDefault(t => t.Question == task)?.Answer);
        }
        foreach (var category in Scores.Concat(after.Scores).Select(s => s.Category).Distinct())
        {
            Check($"Rubric: {category}", Scores.FirstOrDefault(s => s.Category == category)?.Rating,
                after.Scores.FirstOrDefault(s => s.Category == category)?.Rating);
        }
        Check("Post-meeting date", PostMeetingDate, after.PostMeetingDate);
        Check("Did well", DidWell, after.DidWell);
        Check("Could do better", CouldImprove, after.CouldImprove);
        Check("Goal", Goal, after.Goal);
        Check("Action step 1", ActionStep1, after.ActionStep1);
        Check("Action step 2", ActionStep2, after.ActionStep2);
        return changed;
    }
}

// One earlier version of a form, for the form page. ChangedFields are what the change after it
// altered (compared with the next version, or with the form as it is now for the newest).
public sealed record FormRevisionView(int Id, DateTime ReplacedAt, string? ReplacedBy, FormSnapshot Before, IReadOnlyList<string> ChangedFields);
