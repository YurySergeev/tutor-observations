using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Home;
using TutorObservations.Web.Data.Scheduling;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Tests.Home;

public class MyDayRulesTests
{
    private static readonly DateTime Sep10 = new(2026, 9, 10);
    private static readonly DateTime Now = new(2026, 11, 17, 9, 0, 0);

    private static TutorRow Tutor(string last, string? status, DateTime? o1 = null, string first = "Test") =>
        new() { LastName = last, FirstName = first, User = last.ToLowerInvariant(), Status = status, Observ1 = o1 };

    [Fact]
    public void Falling_behind_is_tutors_with_no_observation_new_first_and_never_pas()
    {
        var behind = MyDayRules.FallingBehind(
        [
            Tutor("Zimmer", null),
            Tutor("Adams", null),
            Tutor("Young", ObservationRules.StatusNew),
            Tutor("Brown", ObservationRules.StatusNew),
            Tutor("Done", null, Sep10),
            Tutor("Helper", ObservationRules.StatusPa),
        ]);

        Assert.Equal(["Brown", "Young", "Adams", "Zimmer"], behind.Select(t => t.LastName));
    }

    private static MyObservationRow Mine(int id, ObservationStatus status, DateTime? startsAt, bool overdue) =>
        new(id, $"Tutor {id}", startsAt, startsAt?.AddHours(1), null, null, null, status, null, null, overdue, false);

    [Fact]
    public void My_observations_split_into_the_next_few_and_the_ones_to_close()
    {
        // ListMineAsync's order: scheduled soonest first, then finished work.
        var (upcoming, overdue) = MyDayRules.Split(
        [
            Mine(1, ObservationStatus.Scheduled, Now.AddDays(-3), overdue: true),
            Mine(2, ObservationStatus.Scheduled, Now.AddDays(1), overdue: false),
            Mine(3, ObservationStatus.Scheduled, Now.AddDays(2), overdue: false),
            Mine(4, ObservationStatus.Scheduled, Now.AddDays(3), overdue: false),
            Mine(5, ObservationStatus.Scheduled, Now.AddDays(4), overdue: false),
            Mine(6, ObservationStatus.Completed, Now.AddDays(-5), overdue: false),
            Mine(7, ObservationStatus.Canceled, Now.AddDays(-1), overdue: false),
        ]);

        Assert.Equal([2, 3, 4], upcoming.Select(r => r.ObservationId));
        Assert.Equal([1], overdue.Select(r => r.ObservationId));
    }

    private static SessionRow Session(int id, DateTime startsAt, bool upForGrabs, bool claimable) => new(
        SessionId: id, TutorId: id, TutorName: $"Tutor {id}", StartsAt: startsAt, EndsAt: startsAt.AddHours(1),
        Course: null, Location: null, ObserverInitials: null, IsMine: false, Claimable: claimable, Reason: null,
        FitsAvailability: true, IsOverdue: false, TutorStatus: null, CompletedCount: 0, Priority: SessionPriority.Last,
        UpForGrabs: upForGrabs, ReleasedByInitials: upForGrabs ? "PO" : null);

    [Fact]
    public void Up_for_grabs_is_released_appointments_this_observer_can_take_soonest_first()
    {
        var grabs = MyDayRules.UpForGrabs(
        [
            Session(1, Now.AddDays(3), upForGrabs: true, claimable: true),
            Session(2, Now.AddDays(1), upForGrabs: true, claimable: true),
            // Released, but this observer cannot take it (for example, a clash).
            Session(3, Now.AddDays(2), upForGrabs: true, claimable: false),
            // Claimable, but nobody released it.
            Session(4, Now.AddDays(2), upForGrabs: false, claimable: true),
        ]);

        Assert.Equal([2, 1], grabs.Select(r => r.SessionId));
    }

    [Fact]
    public void Behind_pace_means_fewer_a_week_so_far_than_are_still_needed()
    {
        static MyDayAdminView View(double soFar, double? needed) => new(
            new TutorObservations.Web.Data.Statistics.SemesterStatisticsResult(
                "Fall 2026", Now, Now, new(10, 16, 7, 40, true, false), new(0, 0, 0), new(0, 0, 0), 0, 0, 0,
                new(0, 0, 0, 0, 0, 0, 0), new(0, 0, 0, 0), [], soFar, needed, []),
            []);

        Assert.True(View(soFar: 4.5, needed: 10).BehindPace);
        Assert.False(View(soFar: 12, needed: 10).BehindPace);
        // The semester is over: there is no pace to be behind.
        Assert.False(View(soFar: 4.5, needed: null).BehindPace);
        Assert.False(new MyDayAdminView(null, []).BehindPace);
    }
}
