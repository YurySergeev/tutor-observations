namespace TutorObservations.Web.Data.Mail;

// The email service's sending limits (Azure-managed domain: 5 a minute and 10 an hour per
// subscription). Sends are spaced by these, so the service should never have to refuse one.
// An attempt counts whether or not it succeeded, as it does for the service. Only each email's
// latest attempt is known: a retry replaces its earlier time, so the count can be a little low,
// and the service's 429 covers that gap.
public static class SendingLimits
{
    // Added whenever a send has to wait for a window to clear. The service stamps each request on
    // arrival, a little after our LastAttemptAt, and that delay varies; sending at exactly "a minute
    // after" could still land inside its window.
    public static readonly TimeSpan Margin = TimeSpan.FromSeconds(2);

    // The earliest time (UTC) another email may go, given when the recent attempts were made.
    // Times read back from the database come back with an unspecified kind; the result is always
    // marked UTC so it converts correctly to local time for display.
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

    // When the last of `count` more emails should go, if nothing else is sent meanwhile and the
    // site stays awake. For the "last one at about 4:40 PM" line on the Users page. `count` should
    // include the emails already waiting, not just the new ones.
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
