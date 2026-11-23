using System.Globalization;
using System.Text;

namespace TutorObservations.Web.Data.Scheduling;

public static class ObservationCalendarFile
{
    private const string NewLine = "\r\n";
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById(
        OperatingSystem.IsWindows() ? "Eastern Standard Time" : "America/New_York");

    // Workbook rows, released claims, and cancelled appointments have no active claim to export.
    public static bool IsActiveClaim(ObservationStatus status, int? observerId, string? sessionStatus) =>
        status == ObservationStatus.Scheduled && observerId.HasValue && sessionStatus == SessionStatus.Scheduled;

    public static (DateTime Start, DateTime End)? GetUtcTimes(DateTime startsAt, DateTime endsAt)
    {
        var start = EasternToUtc(startsAt);
        var end = EasternToUtc(endsAt);
        // iCalendar timestamps are precise to the second.
        return start is { } startUtc && end is { } endUtc &&
            endUtc.Ticks / TimeSpan.TicksPerSecond > startUtc.Ticks / TimeSpan.TicksPerSecond
            ? (startUtc, endUtc) : null;
    }

    public static byte[] Build(
        int observationId, DateTime startUtc, DateTime endUtc, DateTimeOffset generatedAt,
        string tutorName, string? course, string? location)
    {
        var output = new StringBuilder();
        void Line(string line)
        {
            // Fold at 75 UTF-8 bytes without splitting a Unicode character.
            var bytes = 0;
            foreach (var rune in line.EnumerateRunes())
            {
                if (bytes + rune.Utf8SequenceLength > 75)
                {
                    output.Append(NewLine).Append(' ');
                    bytes = 1;
                }
                output.Append(rune.ToString());
                bytes += rune.Utf8SequenceLength;
            }
            output.Append(NewLine);
        }

        Line("BEGIN:VCALENDAR");
        Line("VERSION:2.0");
        Line("PRODID:-//Tutoring Observation Platform//Observation Calendar//EN");
        Line("BEGIN:VEVENT");
        Line(FormattableString.Invariant($"UID:observation-{observationId}@tutor-observations"));
        Line($"DTSTAMP:{Timestamp(generatedAt.UtcDateTime)}");
        Line($"DTSTART:{Timestamp(startUtc)}");
        Line($"DTEND:{Timestamp(endUtc)}");
        Line($"SUMMARY:{Escape($"Tutor observation: {tutorName}")}");
        if (!string.IsNullOrWhiteSpace(course)) Line($"DESCRIPTION:{Escape($"Course: {course}")}");
        if (!string.IsNullOrWhiteSpace(location)) Line($"LOCATION:{Escape(location)}");
        Line("END:VEVENT");
        Line("END:VCALENDAR");
        return Encoding.UTF8.GetBytes(output.ToString());
    }

    private static string Timestamp(DateTime utc) =>
        utc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    private static string Escape(string value) =>
        string.Concat(value.Where(c => !char.IsControl(c) || c is '\t' or '\r' or '\n'))
            .Replace("\\", "\\\\")
            .Replace(";", "\\;")
            .Replace(",", "\\,")
            .Replace("\r\n", "\\n")
            .Replace("\r", "\\n")
            .Replace("\n", "\\n");

    private static DateTime? EasternToUtc(DateTime time)
    {
        // Imported Navigate appointments are Eastern wall-clock times, regardless of the host zone.
        var local = DateTime.SpecifyKind(time, DateTimeKind.Unspecified);
        if (Eastern.IsInvalidTime(local)) return null;

        // When the clock repeats an hour, use the first occurrence (the larger UTC offset).
        if (Eastern.IsAmbiguousTime(local))
            return new DateTimeOffset(local, Eastern.GetAmbiguousTimeOffsets(local).Max()).UtcDateTime;

        return TimeZoneInfo.ConvertTimeToUtc(local, Eastern);
    }
}
