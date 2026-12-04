namespace TutorObservations.Web.Data.Mail;

// The email service's limits (Azure-managed domain: 5 a minute, 10 an hour). Sends are spaced to
// stay under them. Only each email's latest attempt is kept, so the count can run a little low;
// the service's 429 covers that.
public static class SendingLimits
{
    // Extra wait after a window clears: the service stamps a request a little after our LastAttemptAt.
    public static readonly TimeSpan Margin = TimeSpan.FromSeconds(2);

    // Earliest UTC time the next email may go. Always marked UTC, since database times come back
    // Unspecified and would convert wrong for display.
    public static DateTime NextSlot(IEnumerable<DateTime> recentAttempts, DateTime now, int perMinute, int perHour)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(perMinute);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(perHour);

        var lastHour = recentAttempts.Where(t => t > now.AddHours(-1)).Order().ToList();
        var slot = now;

        if (lastHour.Count >= perHour)
        {
            slot = Later(slot, lastHour[lastHour.Count - perHour].AddHours(1) + Margin);
        }

        var lastMinute = lastHour.Where(t => t > now.AddMinutes(-1)).ToList();
        if (lastMinute.Count >= perMinute)
        {
            slot = Later(slot, lastMinute[lastMinute.Count - perMinute].AddMinutes(1) + Margin);
        }

        return DateTime.SpecifyKind(slot, DateTimeKind.Utc);
    }

    // When the last of `count` emails (including ones already waiting) should go, if nothing else is
    // sent and the site stays awake. For the "last one at about..." line on the Users page.
    public static DateTime LastOf(int count, IEnumerable<DateTime> recentAttempts, DateTime now, int perMinute, int perHour)
    {
        var attempts = recentAttempts.ToList();
        var at = DateTime.SpecifyKind(now, DateTimeKind.Utc);
        for (var i = 0; i < count; i++)
        {
            at = NextSlot(attempts, at, perMinute, perHour);
            attempts.Add(at);
        }
        return at;
    }

    private static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;
}
