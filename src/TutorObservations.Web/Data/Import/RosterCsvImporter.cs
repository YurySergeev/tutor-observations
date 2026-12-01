using System.Data;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualBasic.FileIO;
using TutorObservations.Web.Data.Audit;

namespace TutorObservations.Web.Data.Import;

public sealed class RosterImportException(string message) : Exception(message);

public sealed record RosterCsvRow(int Line, string FirstName, string LastName, string User, string? Status);
public sealed record RosterTutorSnapshot(int Id, string FirstName, string LastName, string User, string? Status)
{
    internal static RosterTutorSnapshot From(Tutor tutor) =>
        new(tutor.TutorId, tutor.FirstName, tutor.LastName, tutor.User, tutor.Status);
}

// JoinsRoster: the tutor is not on the chosen semester's roster yet (a new tutor, or one back after
// time off), and this import puts them on it.
public sealed record RosterImportChange(RosterCsvRow Row, RosterTutorSnapshot? Before, bool JoinsRoster = false)
{
    public string Action => Before is null ? "Add"
        : Before.FirstName != Row.FirstName || Before.LastName != Row.LastName || Before.Status != Row.Status
            ? "Update" : "Unchanged";
}

public sealed class RosterImportPreview
{
    internal RosterImportPreview(IReadOnlyList<RosterImportChange> changes, IReadOnlyList<RosterTutorSnapshot> missing,
        IReadOnlyList<string> problems, IReadOnlyList<RosterTutorSnapshot> baseline,
        int? semesterId, string? semesterName, IReadOnlyList<int> rosterBaseline)
    {
        Changes = changes;
        Missing = missing;
        Problems = problems;
        Baseline = baseline;
        SemesterId = semesterId;
        SemesterName = semesterName;
        RosterBaseline = rosterBaseline;
    }

    public IReadOnlyList<RosterImportChange> Changes { get; }

    // Tutors on the semester's roster (every saved tutor while there is no semester) who are not in the file.
    public IReadOnlyList<RosterTutorSnapshot> Missing { get; }
    public IReadOnlyList<string> Problems { get; }
    internal IReadOnlyList<RosterTutorSnapshot> Baseline { get; }

    // The semester whose roster this import changes; null while no semester has been set up.
    public int? SemesterId { get; }
    public string? SemesterName { get; }
    internal IReadOnlyList<int> RosterBaseline { get; }

    public int ToAdd => Changes.Count(c => c.Action == "Add");
    public int ToUpdate => Changes.Count(c => c.Action == "Update");
    public int Unchanged => Changes.Count(c => c.Action == "Unchanged");
    public int ToJoin => Changes.Count(c => c.JoinsRoster);

    // removeMissing: the GA also asked to take the missing tutors off the semester's roster.
    public bool CanApplyWith(bool removeMissing) => Problems.Count == 0
        && (ToAdd + ToUpdate + ToJoin > 0 || (removeMissing && SemesterId is not null && Missing.Count > 0));
}

public sealed record RosterImportResult(int Added, int Updated, int Unchanged, int Missing, int Joined = 0, int Removed = 0);

// Only the roster fields from the CSV are written. Notes, observations, forms, sessions and
// accounts are untouched, and no tutor is ever deleted. Everyone in the file goes on the chosen
// semester's roster. Tutors missing from the file stay on it, so a partial file is safe, unless the
// GA asks for them to be taken off that semester's roster (their history stays).
public sealed class RosterCsvImporter(IDbContextFactory<ApplicationDbContext> factory, AuditLog audit, ICurrentUser currentUser)
{
    public const int MaxRows = 5000;
    public const long MaxFileSize = 5 * 1024 * 1024;

    // semesterId: the semester whose roster the file is for. Without one, the newest semester: the
    // one just set up for next term, or the current one.
    public async Task<RosterImportPreview> AnalyzeAsync(TextReader reader, int? semesterId = null, CancellationToken ct = default)
    {
        await RequireAdminAsync();
        var problems = new List<string>();
        var rows = ReadRows(reader, problems);
        await using var db = await factory.CreateDbContextAsync(ct);

        var semester = semesterId is { } id
            ? await db.Semesters.AsNoTracking().FirstOrDefaultAsync(s => s.SemesterId == id, ct)
              ?? throw new RosterImportException("That semester no longer exists. Choose another one.")
            : await db.Semesters.AsNoTracking().OrderByDescending(s => s.StartDate).FirstOrDefaultAsync(ct);
        var onRoster = (await SemesterRoster.TutorsOn(db, semester?.SemesterId).Select(t => t.TutorId).ToListAsync(ct)).ToHashSet();
        var rosterBaseline = await RosterRowsAsync(db, semester?.SemesterId, ct);

        var roster = (await db.Tutors.AsNoTracking().OrderBy(t => t.TutorId).ToListAsync(ct))
            .Select(RosterTutorSnapshot.From).ToArray();
        var byUser = new Dictionary<string, RosterTutorSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var tutor in roster)
        {
            if (!byUser.TryAdd(UserKey(tutor.User), tutor))
                problems.Add($"The saved roster has duplicate username '{UserKey(tutor.User)}'. Fix it before importing.");
        }
        var changes = rows.Select(row =>
        {
            var before = byUser.GetValueOrDefault(row.User);
            return new RosterImportChange(row, before, semester is not null && (before is null || !onRoster.Contains(before.Id)));
        }).ToArray();
        var users = rows.Select(row => row.User).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = roster.Where(t => onRoster.Contains(t.Id) && !users.Contains(UserKey(t.User)))
            .OrderBy(t => t.LastName).ThenBy(t => t.FirstName).ToArray();
        return new(changes, missing, problems.ToArray(), roster, semester?.SemesterId, semester?.Name, rosterBaseline);
    }

    public async Task<RosterImportResult> ApplyAsync(RosterImportPreview preview, bool removeMissing = false, CancellationToken ct = default)
    {
        var actor = await RequireAdminAsync();
        if (!preview.CanApplyWith(removeMissing))
            throw new RosterImportException("There are no valid changes to apply. Correct any file problems and upload it again.");

        // Check the reviewed roster and save under one transaction. A roster edit made while the
        // GA was reviewing must be previewed again, not silently overwritten by an old plan.
        await using var strategyDb = await factory.CreateDbContextAsync(ct);
        return await strategyDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var tutors = await db.Tutors.OrderBy(t => t.TutorId).ToListAsync(ct);
            if (!tutors.Select(RosterTutorSnapshot.From).SequenceEqual(preview.Baseline)
                || !(await RosterRowsAsync(db, preview.SemesterId, ct)).SequenceEqual(preview.RosterBaseline)
                || (preview.SemesterId is { } chosen && !await db.Semesters.AnyAsync(s => s.SemesterId == chosen, ct)))
                throw new RosterImportException("The roster changed since this preview. Upload the CSV again to review the latest changes.");

            if (preview.SemesterId is { } semesterId)
            {
                // A semester from before rosters existed counts every tutor; save that list first.
                await SemesterRoster.EnsureSavedAsync(db, semesterId, ct);
            }

            var byId = tutors.ToDictionary(t => t.TutorId);
            foreach (var change in preview.Changes)
            {
                var row = change.Row;
                var tutor = change.Before is null ? new Tutor { User = row.User } : byId[change.Before.Id];
                if (change.Action != "Unchanged")
                {
                    tutor.FirstName = row.FirstName;
                    tutor.LastName = row.LastName;
                    tutor.Status = row.Status;
                    tutor.Version = Guid.NewGuid(); // an open grid row with the old values can't overwrite this
                    if (change.Before is null) db.Tutors.Add(tutor);
                }
                if (change.JoinsRoster && preview.SemesterId is { } joinId)
                {
                    db.SemesterTutors.Add(new SemesterTutor { SemesterId = joinId, Tutor = tutor });
                }
            }

            var removed = 0;
            if (removeMissing && preview.SemesterId is { } offId && preview.Missing.Count > 0)
            {
                var missingIds = preview.Missing.Select(t => t.Id).ToList();
                var rows = await db.SemesterTutors.Where(r => r.SemesterId == offId && missingIds.Contains(r.TutorId)).ToListAsync(ct);
                db.SemesterTutors.RemoveRange(rows);
                removed = rows.Count;
            }

            var result = new RosterImportResult(preview.ToAdd, preview.ToUpdate, preview.Unchanged, preview.Missing.Count,
                preview.SemesterId is null ? 0 : preview.ToJoin, removed);
            var forSemester = preview.SemesterName is null ? "" : $" for {preview.SemesterName}";
            var missingPart = removed > 0
                ? $"{removed} missing {Tutors(removed)} taken off the roster"
                : $"{result.Missing} missing {Tutors(result.Missing)} kept";
            await audit.AddAsync(db, new AuditRecord(AuditActions.RosterImport,
                $"Imported the tutor roster{forSemester}: {result.Added} added, {result.Updated} updated, {result.Joined} put on the roster; {missingPart}",
                EntityType: "Import", Details: new
                {
                    Semester = preview.SemesterName,
                    result.Added, result.Updated, result.Unchanged, result.Missing, result.Joined, result.Removed,
                }), actor);
            try
            {
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            catch (DbUpdateException)
            {
                throw new RosterImportException("The roster could not be saved. Nothing was imported. Upload the CSV again and review the latest roster.");
            }
            return result;
        });
    }

    private async Task<AuditActor> RequireAdminAsync()
    {
        var actor = await currentUser.GetAsync();
        if (actor.Role is not (Roles.GraduateAssistant or Roles.DepartmentHead))
            throw new UnauthorizedAccessException("Only Graduate Assistants and the Department Head can import the roster.");
        return actor;
    }

    public static string StatusLabel(string? status) => status switch { "New" => "New", "PA" => "PA", _ => "Returning" };

    private static string Tutors(int count) => count == 1 ? "tutor" : "tutors";

    // The semester's saved roster rows, to notice a roster change between preview and import.
    private static async Task<List<int>> RosterRowsAsync(ApplicationDbContext db, int? semesterId, CancellationToken ct) =>
        semesterId is { } id
            ? await db.SemesterTutors.Where(r => r.SemesterId == id).Select(r => r.TutorId).OrderBy(t => t).ToListAsync(ct)
            : [];

    private static string UserKey(string value)
    {
        var user = value.Trim().ToLowerInvariant();
        return user.EndsWith("@kent.edu", StringComparison.Ordinal) ? user[..^9] : user;
    }

    private static List<RosterCsvRow> ReadRows(TextReader reader, List<string> problems)
    {
        var rows = new List<RosterCsvRow>();
        using var parser = new TextFieldParser(reader) { HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = true };
        parser.SetDelimiters(",");
        try
        {
            if (parser.EndOfData) { problems.Add("The file has no data rows."); return rows; }
            var headers = parser.ReadFields()!.Select(h => h.Trim().TrimStart('\uFEFF').ToLowerInvariant()).ToArray();
            int Column(params string[] aliases)
            {
                var matches = Enumerable.Range(0, headers.Length).Where(i => aliases.Contains(headers[i])).ToArray();
                if (matches.Length > 1) problems.Add($"More than one column matches '{aliases[0]}'. Keep just one.");
                return matches.FirstOrDefault(-1);
            }
            var first = Column("first name", "firstname", "first");
            var last = Column("last name", "lastname", "last");
            var name = Column("name", "tutor name", "full name");
            var user = Column("kent username", "username", "user", "tutor username", "kent email");
            var status = Column("status", "tutor status");
            if ((first < 0 || last < 0) && name < 0) problems.Add("Include First Name and Last Name columns, or a Name column.");
            if ((first >= 0) != (last >= 0)) problems.Add("First Name and Last Name must be supplied together.");
            if (user < 0) problems.Add("Include a Kent Username column.");
            if (status < 0) problems.Add("Include a Status column: New, Returning or PA.");
            if (problems.Count > 0) return rows;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var count = 0;
            while (!parser.EndOfData)
            {
                var line = (int)parser.LineNumber;
                var fields = parser.ReadFields()!;
                if (fields.All(string.IsNullOrWhiteSpace)) continue;
                if (++count > MaxRows) { problems.Add($"The file has more than {MaxRows:N0} tutors. Split it into smaller files."); break; }
                if (fields.Length != headers.Length) { problems.Add($"Row {line}: the number of fields does not match the header. Quote names containing commas."); continue; }
                string Get(int index) => index < 0 ? "" : fields[index].Trim();
                var firstName = Get(first);
                var lastName = Get(last);
                if (first < 0)
                {
                    var fullName = Get(name);
                    var comma = fullName.IndexOf(',');
                    var space = fullName.IndexOf(' ');
                    if (comma >= 0) { lastName = fullName[..comma].Trim(); firstName = fullName[(comma + 1)..].Trim(); }
                    else if (space >= 0) { firstName = fullName[..space].Trim(); lastName = fullName[(space + 1)..].Trim(); }
                }
                var username = UserKey(Get(user));
                var rawStatus = Get(status).ToLowerInvariant();
                var rowProblems = new List<string>();
                if (firstName.Length is 0 or > 100 || lastName.Length is 0 or > 100 || firstName.Any(char.IsControl) || lastName.Any(char.IsControl))
                    rowProblems.Add("first and last names must each contain 1–100 characters on one line");
                if (username.Length is 0 or > 50 || !Regex.IsMatch(username, "^[a-z0-9][a-z0-9._-]*$"))
                    rowProblems.Add("use a valid Kent username or @kent.edu email (up to 50 characters)");
                if (rawStatus is not ("new" or "returning" or "pa" or "program assistant"))
                    rowProblems.Add("status must be New, Returning or PA");
                if (!seen.Add(username)) rowProblems.Add($"username '{username}' appears more than once");
                if (rowProblems.Count > 0) { problems.Add($"Row {line}: {string.Join("; ", rowProblems)}."); continue; }
                rows.Add(new(line, firstName, lastName, username, rawStatus == "new" ? "New" : rawStatus is "pa" or "program assistant" ? "PA" : null));
            }
        }
        catch (MalformedLineException ex)
        {
            problems.Add($"Row {ex.LineNumber}: malformed CSV. Check for an unclosed quote or an extra comma.");
        }
        if (rows.Count == 0 && problems.Count == 0) problems.Add("The file has no data rows.");
        return rows;
    }
}
