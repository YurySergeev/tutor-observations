namespace TutorObservations.Web.Data.Import;

// Plain records read from the ASC "Observation Tracking & Scheduling" workbook,
// before anything is matched up or written to the database.

// One row of the Tracking tab.
public sealed record ParsedTutor(
    int Row,
    string Name,            // "Last, First"
    string Username,        // USER column
    string? Status,         // "New", "PA" or null
    DateTime? Observation1,
    DateTime? Observation2,
    string? Notes);

// One entry of a PA list (First / Last / Initials columns).
public sealed record ParsedProgramAssistant(string Initials, string FirstName, string LastName, string Source);

// One row of a monthly scheduling tab (for example "Aug 30 to Sept 30").
public sealed record ParsedAttempt(
    string Sheet,
    int Row,
    string? ObserverInitials,   // Observing PA
    string TutorName,
    DateTime? Date,
    TimeSpan? Time,
    MeetingType? MeetingType,
    AppointmentType? AppointmentType,
    string? Location,
    bool? Happened);            // Did Observ happen? Yes / No / blank

public sealed class ParsedWorkbook
{
    public List<ParsedTutor> Tutors { get; } = [];
    public List<ParsedProgramAssistant> ProgramAssistants { get; } = [];
    public List<ParsedAttempt> Attempts { get; } = [];
    public List<string> ScheduleSheets { get; } = [];
    public ImportReport Report { get; } = new();
}

public enum IssueSeverity { Info, Warning, Error }

public sealed record ImportIssue(IssueSeverity Severity, string Where, string Message)
{
    public override string ToString() => $"{Severity,-7} {Where,-28} {Message}";
}

public sealed class ImportReport
{
    public List<ImportIssue> Issues { get; } = [];

    public void Info(string where, string message) => Issues.Add(new(IssueSeverity.Info, where, message));
    public void Warn(string where, string message) => Issues.Add(new(IssueSeverity.Warning, where, message));
    public void Error(string where, string message) => Issues.Add(new(IssueSeverity.Error, where, message));

    public bool HasErrors => Issues.Any(i => i.Severity == IssueSeverity.Error);
    public int Count(IssueSeverity severity) => Issues.Count(i => i.Severity == severity);
}
