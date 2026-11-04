using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace TutorObservations.Web.Data;

public record ParsedSession(
    string ExternalKey, int TutorId, string TutorUser,
    DateTime StartsAt, DateTime EndsAt, string? Course, string? Location);

public class ImportPreview
{
    public List<ParsedSession> Rows { get; } = new();
    public List<string> Problems { get; } = new();
    public SortedSet<string> UnmatchedTutors { get; } = new();
    public int ToAdd { get; set; }
    public int ToUpdate { get; set; }
    public int ToCancel { get; set; }
    public int Unchanged { get; set; }
}

public class AppointmentImporter(IDbContextFactory<ApplicationDbContext> factory)
{
    // PLACEHOLDER header names. Add the real column names from the Navigate report here.
    // Student name, ID and email columns are deliberately not listed: they are never read.
    private static readonly Dictionary<string, string[]> Aliases = new()
    {
        ["id"]       = ["appointment id", "appt id", "appointmentid", "id"],
        ["tutor"]    = ["tutor username", "tutor", "tutor email", "tutor user", "staff", "staff username", "provider"],
        ["start"]    = ["start time", "start", "start date", "start datetime", "appointment start"],
        ["end"]      = ["end time", "end", "end date", "end datetime", "appointment end"],
        ["course"]   = ["course", "subject", "class", "service"],
        ["location"] = ["location", "center", "room"],
    };

    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    // Reads the CSV from memory and works out what would change. Nothing is saved here.
    public async Task<ImportPreview> AnalyzeAsync(TextReader reader)
    {
        var p = new ImportPreview();
        var table = ParseCsv(reader);
        if (table.Count < 2)
        {
            p.Problems.Add("The file has no data rows.");
            return p;
        }

        var header = table[0].Select(Norm).ToList();
        int Find(string key)
        {
            foreach (var a in Aliases[key])
            {
                var i = header.IndexOf(a);
                if (i >= 0) return i;
            }
            return -1;
        }

        int iId = Find("id"), iTutor = Find("tutor"), iStart = Find("start"),
            iEnd = Find("end"), iCourse = Find("course"), iLoc = Find("location");

        if (iTutor < 0 || iStart < 0 || iEnd < 0)
        {
            var missing = new List<string>();
            if (iTutor < 0) missing.Add("tutor");
            if (iStart < 0) missing.Add("start time");
            if (iEnd < 0) missing.Add("end time");
            p.Problems.Add("Could not find the column(s): " + string.Join(", ", missing) + ".");
            p.Problems.Add("Columns in the file: " + string.Join(", ", table[0]));
            return p;
        }

        await using var db = await factory.CreateDbContextAsync();

        // Match tutors by Kent username (the part before @), against the roster's USER column.
        var roster = await db.Tutors.Select(t => new { Id = t.TutorId, t.User }).ToListAsync();
        var tutorIds = new Dictionary<string, int>();
        foreach (var t in roster)
        {
            var k = TutorKey(t.User);
            if (k != "" && !tutorIds.ContainsKey(k)) tutorIds[k] = t.Id;
        }

        var seen = new HashSet<string>();
        for (int i = 1; i < table.Count; i++)
        {
            var row = table[i];
            if (row.All(string.IsNullOrWhiteSpace)) continue;

            string Get(int idx) => idx >= 0 && idx < row.Length ? row[idx].Trim() : "";

            var tutorRaw = Get(iTutor);
            var key = TutorKey(tutorRaw);
            if (!tutorIds.TryGetValue(key, out var tutorId))
            {
                p.UnmatchedTutors.Add(tutorRaw == "" ? "(blank)" : tutorRaw);
                continue;
            }

            if (!DateTime.TryParse(Get(iStart), Us, DateTimeStyles.None, out var start) ||
                !DateTime.TryParse(Get(iEnd), Us, DateTimeStyles.None, out var end) ||
                end <= start)
            {
                p.Problems.Add($"Row {i + 1}: could not read a valid start and end time.");
                continue;
            }

            var id = Get(iId);
            var ext = id != "" ? "nav:" + id : $"{key}|{start:yyyyMMddHHmm}";
            if (!seen.Add(ext))
            {
                p.Problems.Add($"Row {i + 1}: duplicate appointment, skipped.");
                continue;
            }

            p.Rows.Add(new ParsedSession(ext, tutorId, key, start, end,
                NullIfEmpty(Get(iCourse)), NullIfEmpty(Get(iLoc))));
        }

        var plan = await BuildPlan(db, p.Rows);
        p.ToAdd = plan.Add.Count;
        p.ToUpdate = plan.Update.Count;
        p.ToCancel = plan.Cancel.Count;
        p.Unchanged = plan.Unchanged;
        return p;
    }

    // Saves the changes: adds new sessions, updates changed ones, cancels ones missing from the file.
    public async Task<(int Added, int Updated, int Cancelled)> ApplyAsync(ImportPreview preview)
    {
        await using var db = await factory.CreateDbContextAsync();
        var plan = await BuildPlan(db, preview.Rows);
        var now = DateTime.UtcNow;

        foreach (var r in plan.Add)
        {
            db.TutoringSessions.Add(new TutoringSession
            {
                ExternalKey = r.ExternalKey,
                TutorId = r.TutorId,
                StartsAt = r.StartsAt,
                EndsAt = r.EndsAt,
                Course = r.Course,
                Location = r.Location,
                Status = SessionStatus.Scheduled,
                LastImportedAt = now
            });
        }

        foreach (var (s, r) in plan.Update)
        {
            s.TutorId = r.TutorId;
            s.StartsAt = r.StartsAt;
            s.EndsAt = r.EndsAt;
            s.Course = r.Course;
            s.Location = r.Location;
            s.Status = SessionStatus.Scheduled;
            s.LastImportedAt = now;
        }

        foreach (var s in plan.Cancel)
        {
            s.Status = SessionStatus.Canceled;
            s.LastImportedAt = now;
        }

        // An observation booked on a session that disappeared from Navigate is released too.
        var cancelledIds = plan.Cancel.Select(s => s.Id).ToList();
        if (cancelledIds.Count > 0)
        {
            var affected = await db.Observations
                .Where(o => o.TutoringSessionId != null
                         && cancelledIds.Contains(o.TutoringSessionId.Value)
                         && o.Status == ObservationStatus.Scheduled)
                .ToListAsync();
            foreach (var observation in affected)
            {
                observation.Status = ObservationStatus.Canceled;
                observation.ObservationNumber = null;
                observation.Notes = "Appointment removed from the Navigate export.";
            }
        }

        await db.SaveChangesAsync();
        return (plan.Add.Count, plan.Update.Count, plan.Cancel.Count);
    }

    private sealed class Plan
    {
        public List<ParsedSession> Add { get; } = new();
        public List<(TutoringSession Session, ParsedSession Row)> Update { get; } = new();
        public List<TutoringSession> Cancel { get; set; } = new();
        public int Unchanged { get; set; }
    }

    private static async Task<Plan> BuildPlan(ApplicationDbContext db, List<ParsedSession> rows)
    {
        var plan = new Plan();
        if (rows.Count == 0) return plan;

        var min = rows.Min(r => r.StartsAt);
        var max = rows.Max(r => r.EndsAt);
        var keys = rows.Select(r => r.ExternalKey).ToList();

        var existing = await db.TutoringSessions
            .Where(s => keys.Contains(s.ExternalKey) || (s.StartsAt >= min && s.StartsAt <= max))
            .ToListAsync();
        var byKey = existing.ToDictionary(s => s.ExternalKey);
        var fileKeys = keys.ToHashSet();

        foreach (var r in rows)
        {
            if (byKey.TryGetValue(r.ExternalKey, out var s))
            {
                var changed = s.TutorId != r.TutorId || s.StartsAt != r.StartsAt || s.EndsAt != r.EndsAt ||
                              s.Course != r.Course || s.Location != r.Location ||
                              s.Status != SessionStatus.Scheduled;
                if (changed) plan.Update.Add((s, r)); else plan.Unchanged++;
            }
            else
            {
                plan.Add.Add(r);
            }
        }

        // Only sessions inside the file's date range can be cancelled by being absent.
        plan.Cancel = existing
            .Where(s => s.Status == SessionStatus.Scheduled
                        && !fileKeys.Contains(s.ExternalKey)
                        && s.StartsAt >= min && s.StartsAt <= max)
            .ToList();
        return plan;
    }

    private static string Norm(string s) =>
        string.Join(' ', (s ?? "").Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static string TutorKey(string? s)
    {
        s = (s ?? "").Trim().ToLowerInvariant();
        var at = s.IndexOf('@');
        return at >= 0 ? s[..at] : s;
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;

    // Small CSV reader: handles quoted fields, commas inside quotes, and Windows line endings.
    private static List<string[]> ParseCsv(TextReader reader)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        int ch;
        while ((ch = reader.Read()) != -1)
        {
            var c = (char)ch;
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (reader.Peek() == '"') { sb.Append('"'); reader.Read(); }
                    else inQuotes = false;
                }
                else sb.Append(c);
            }
            else if (c == '"') inQuotes = true;
            else if (c == ',') { row.Add(sb.ToString()); sb.Clear(); }
            else if (c == '\r') { }
            else if (c == '\n')
            {
                row.Add(sb.ToString()); sb.Clear();
                rows.Add(row.ToArray()); row.Clear();
            }
            else sb.Append(c);
        }
        if (sb.Length > 0 || row.Count > 0)
        {
            row.Add(sb.ToString());
            rows.Add(row.ToArray());
        }
        return rows;
    }
}