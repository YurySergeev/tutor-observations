using Microsoft.AspNetCore.Identity;

namespace TutorObservations.Web.Data.Accounts;

// One pasted line. Line is the line number in what was pasted, for "same email as line 3".
public sealed record BulkRow(int Line, string DisplayName, string Email, string Role, IReadOnlyList<string> Problems)
{
    public bool Ok => Problems.Count == 0;
}

public sealed record BulkParse(IReadOnlyList<BulkRow> Rows, string? Error);

// Reads the "Add several users" box: one person per line, Name, Email, Role. Comma-separated,
// semicolon-separated, or tab-separated when it was copied from Excel. A first line that names the
// columns is skipped. Checks only what the text itself can show; UserAccountService adds
// "already has an account".
public static class BulkAccountParser
{
    public const int MaxRows = 200;

    private static readonly string[] HeaderWords = ["NAME", "FULLNAME", "EMAIL", "EMAILADDRESS", "ROLE"];

    // allowedEmailChars is what Identity will accept in a user name (the email is the user name).
    public static BulkParse Parse(string? text, string defaultRole, string? allowedEmailChars = null)
    {
        if (!Roles.All.Contains(defaultRole))
        {
            return new BulkParse([], "Choose a valid default role.");
        }

        allowedEmailChars ??= new UserOptions().AllowedUserNameCharacters;
        text = (text ?? "").TrimStart('\uFEFF');

        var records = CsvText.Parse(new StringReader(text), DelimiterFor(text));
        var rows = new List<BulkRow>();
        var firstLineOfEmail = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var seenContent = false;
        var nextLine = 1;

        foreach (var record in records)
        {
            // A quoted cell can hold line breaks, so one record can cover several pasted lines.
            var line = nextLine;
            var spans = record.Sum(c => c.Count(ch => ch == '\n'));
            nextLine += 1 + spans;

            var cells = record.Select(TrimCell).ToArray();
            if (cells.All(string.IsNullOrEmpty))
            {
                continue;
            }
            var firstContentLine = !seenContent;
            seenContent = true;
            if (firstContentLine && IsHeader(cells))
            {
                continue; // header row (blank lines may come before it)
            }

            var name = cells.ElementAtOrDefault(0) ?? "";
            var email = cells.ElementAtOrDefault(1) ?? "";
            var roleText = cells.ElementAtOrDefault(2) ?? "";
            var role = defaultRole;
            var problems = new List<string>();

            if (cells.Count(c => c.Length > 0) == 1)
            {
                problems.Add("Expected Name, Email, Role separated by commas or tabs");
            }
            else if (name.Contains('@') && !email.Contains('@'))
            {
                problems.Add("Name and email look swapped: expected Name, Email, Role");
            }
            else
            {
                CheckName(name, problems);
                CheckEmail(email, allowedEmailChars, line, firstLineOfEmail, problems);
                if (roleText.Length > 0 && !Roles.TryParse(roleText, out role))
                {
                    problems.Add($"Unknown role \"{roleText}\": use PA, GA or Dept Head");
                }
                if (cells.Skip(3).Any(c => c.Length > 0))
                {
                    problems.Add("Too many columns: expected Name, Email, Role");
                }
            }

            if (spans > 0)
            {
                problems.Add("A cell runs onto the next line: check for a quote mark (\") that is not closed");
            }

            rows.Add(new BulkRow(line, name, email, role, problems));
            if (rows.Count > MaxRows)
            {
                return new BulkParse([], $"Add at most {MaxRows} accounts at a time.");
            }
        }

        return rows.Count == 0
            ? new BulkParse([], "Paste at least one line: Name, Email, Role.")
            : new BulkParse(rows, null);
    }

    // Decided by the first non-blank line: tab, else semicolon (when there are no commas), else comma.
    private static char DelimiterFor(string text)
    {
        var first = text.Split('\n').FirstOrDefault(l => l.Any(c => !char.IsWhiteSpace(c))) ?? "";
        if (first.Contains('\t'))
        {
            return '\t';
        }
        return first.Contains(';') && !first.Contains(',') ? ';' : ',';
    }

    private static string TrimCell(string cell)
    {
        static bool Junk(char c) => char.IsWhiteSpace(c) || c is '\u200B' or '\uFEFF';
        var start = 0;
        var end = cell.Length;
        while (start < end && Junk(cell[start])) start++;
        while (end > start && Junk(cell[end - 1])) end--;
        return cell[start..end];
    }

    private static bool IsHeader(string[] cells) =>
        !cells.Any(c => c.Contains('@'))
        && cells.Any(c => HeaderWords.Contains(new string(c.Where(char.IsLetter).ToArray()).ToUpperInvariant()));

    private static void CheckName(string name, List<string> problems)
    {
        if (name.Length == 0)
        {
            problems.Add("Name is missing");
        }
        else if (name.Length > 100)
        {
            problems.Add("Name is longer than 100 characters");
        }
    }

    private static void CheckEmail(string email, string allowedChars, int line, Dictionary<string, int> firstLineOfEmail, List<string> problems)
    {
        if (email.Length == 0)
        {
            problems.Add("Email is missing");
        }
        else if (email.Contains('<') && email.Contains('>'))
        {
            problems.Add("Write the email on its own, without a name or <>");
        }
        else if (!LooksLikeEmail(email, allowedChars))
        {
            problems.Add("Email is not valid");
        }
        else if (firstLineOfEmail.TryGetValue(email, out var first))
        {
            problems.Add($"Same email as line {first}");
        }
        else
        {
            firstLineOfEmail[email] = line;
        }
    }

    // Matches what account creation will accept, since the email becomes the user name.
    private static bool LooksLikeEmail(string email, string allowedChars)
    {
        var at = email.IndexOf('@');
        if (email.Length > 256 || at <= 0 || at != email.LastIndexOf('@') || !email.All(allowedChars.Contains))
        {
            return false;
        }
        var domain = email[(at + 1)..];
        return !domain.EndsWith('.') && domain.Where((c, i) => c == '.' && i > 0).Any();
    }
}
