using TutorObservations.Web.Data.Mail;

namespace TutorObservations.Tests.Mail;

public class SendingLimitsTests
{
    private static readonly DateTime Now = new(2026, 11, 18, 15, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Margin = SendingLimits.Margin;

    [Fact]
    public void With_nothing_sent_recently_the_next_email_can_go_now() =>
        Assert.Equal(Now, SendingLimits.NextSlot([], Now, perMinute: 5, perHour: 10));

    [Fact]
    public void Under_both_limits_the_next_email_can_go_now() =>
        Assert.Equal(Now, SendingLimits.NextSlot(
            [Now.AddSeconds(-40), Now.AddSeconds(-30), Now.AddSeconds(-20), Now.AddSeconds(-10)], Now, 5, 10));

    [Fact]
    public void A_full_minute_waits_until_the_oldest_of_that_minute_is_a_minute_old()
    {
        DateTime[] lastMinute = [Now.AddSeconds(-50), Now.AddSeconds(-40), Now.AddSeconds(-30), Now.AddSeconds(-20), Now.AddSeconds(-10)];
        Assert.Equal(Now.AddSeconds(10) + Margin, SendingLimits.NextSlot(lastMinute, Now, 5, 10));
    }

    [Fact]
    public void A_full_hour_waits_until_the_oldest_of_that_hour_is_an_hour_old()
    {
        var lastHour = Enumerable.Range(1, 10).Select(i => Now.AddMinutes(-55 + i)).ToList(); // -54 .. -45 min
        Assert.Equal(Now.AddMinutes(6) + Margin, SendingLimits.NextSlot(lastHour, Now, 5, 10));
    }

    [Fact]
    public void Attempts_older_than_an_hour_do_not_count() =>
        Assert.Equal(Now, SendingLimits.NextSlot(
            Enumerable.Range(0, 10).Select(i => Now.AddMinutes(-61 - i)), Now, 5, 10));

    [Fact]
    public void An_attempt_exactly_a_minute_old_no_longer_counts_and_order_does_not_matter() =>
        Assert.Equal(Now, SendingLimits.NextSlot(
            [Now.AddSeconds(-10), Now.AddMinutes(-1), Now.AddSeconds(-30), Now.AddSeconds(-20), Now.AddSeconds(-40)], Now, 5, 10));

    [Fact]
    public void Times_read_back_from_the_database_still_give_a_utc_slot()
    {
        // datetime2 values come back with an unspecified kind.
        var fromDb = Enumerable.Range(1, 10)
            .Select(i => DateTime.SpecifyKind(Now.AddMinutes(-55 + i), DateTimeKind.Unspecified));

        var slot = SendingLimits.NextSlot(fromDb, Now, 5, 10);

        Assert.Equal(Now.AddMinutes(6) + Margin, slot);
        Assert.Equal(DateTimeKind.Utc, slot.Kind);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_limit_below_one_is_refused(int limit)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SendingLimits.NextSlot([], Now, perMinute: limit, perHour: 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => SendingLimits.NextSlot([], Now, perMinute: 5, perHour: limit));
    }

    // Each wait adds the safety margin, so the exact time runs a few seconds past the round minute.
    [Theory]
    [InlineData(1, 0)]
    [InlineData(5, 0)]
    [InlineData(6, 1)]
    [InlineData(10, 1)]
    [InlineData(11, 60)]
    [InlineData(25, 120)] // Azure-managed domain: 25 invitations take two hours
    public void The_last_of_a_batch_goes_out_when_the_limits_allow(int count, int minutesLater)
    {
        var expected = Now.AddMinutes(minutesLater);
        Assert.InRange(SendingLimits.LastOf(count, [], Now, 5, 10), expected, expected.AddSeconds(10));
    }

    [Fact]
    public void A_batch_waits_behind_what_was_sent_recently()
    {
        var lastHour = Enumerable.Range(1, 10).Select(i => Now.AddMinutes(-55 + i)).ToList(); // -54 .. -45 min
        Assert.Equal(Now.AddMinutes(6) + Margin, SendingLimits.LastOf(1, lastHour, Now, 5, 10));
    }
}
