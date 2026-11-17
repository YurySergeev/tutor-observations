using TutorObservations.Web.Data.Scheduling;
using TutorObservations.Web.Data.Statistics;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Web.Data.Home;

// What the "My day" panel shows an observer.
public sealed record MyDayStaffView(
    IReadOnlyList<MyObservationRow> Upcoming,
    IReadOnlyList<MyObservationRow> Overdue,
    IReadOnlyList<SessionRow> UpForGrabs);

// What the "Semester at a glance" panel shows a GA or the Dept Head. Null stats: no semester yet.
public sealed record MyDayAdminView(SemesterStatisticsResult? Stats, IReadOnlyList<TutorRow> FallingBehind)
{
    // Doing fewer a week than the semester still needs.
    public bool BehindPace => Stats?.NeededPerWeek is { } needed && Stats.AveragePerWeekSoFar < needed;
}

// The choices behind the home page panels, kept out of the page so they can be tested.
public static class MyDayRules
{
    public const int UpcomingShown = 3;

    // Tutors with no completed observation this semester, new tutors first. PAs are not observed,
    // so they are never behind; this matches "None yet" on Statistics.
    public static List<TutorRow> FallingBehind(IEnumerable<TutorRow> roster) =>
        roster
            .Where(t => !ObservationRules.IsProgramAssistant(t) && t.ObsCount == 0)
            .OrderBy(t => ObservationRules.IsNew(t) ? 0 : 1)
            .ThenBy(t => t.LastName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.FirstName, StringComparer.OrdinalIgnoreCase)
            .ToList();

    // The observer's still-scheduled observations: the next few still to come, and every one past its
    // date that has not been closed. ListMineAsync already sorts scheduled ones soonest first.
    public static (List<MyObservationRow> Upcoming, List<MyObservationRow> Overdue) Split(IEnumerable<MyObservationRow> mine)
    {
        var scheduled = mine.Where(r => r.Status == ObservationStatus.Scheduled).ToList();
        return (scheduled.Where(r => !r.IsOverdue).Take(UpcomingShown).ToList(),
                scheduled.Where(r => r.IsOverdue).ToList());
    }

    // Released appointments this observer could take now, soonest first.
    public static List<SessionRow> UpForGrabs(IEnumerable<SessionRow> board) =>
        board.Where(r => r.UpForGrabs && r.Claimable).OrderBy(r => r.StartsAt).ToList();
}

public sealed class MyDayService(SchedulingService scheduling, StatisticsService statistics, TrackingService tracking)
{
    public const int UpForGrabsDays = 7;

    public async Task<MyDayStaffView> GetStaffAsync(int observerId, DateTime now)
    {
        var (upcoming, overdue) = MyDayRules.Split(await scheduling.ListMineAsync(observerId, now));
        var board = await scheduling.ListBoardAsync(observerId, now.Date, now.Date.AddDays(UpForGrabsDays), now);
        return new MyDayStaffView(upcoming, overdue, MyDayRules.UpForGrabs(board));
    }

    public async Task<MyDayAdminView> GetAdminAsync(CancellationToken ct = default)
    {
        var stats = await statistics.GetAsync(includeObservers: false, ct);
        if (stats is null)
        {
            return new MyDayAdminView(null, []);
        }
        return new MyDayAdminView(stats, MyDayRules.FallingBehind(await tracking.GetRowsAsync(ct)));
    }
}
