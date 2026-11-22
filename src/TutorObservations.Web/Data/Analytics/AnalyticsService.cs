
using Microsoft.EntityFrameworkCore;
using TutorObservations.Web.Data;

namespace TutorObservations.Web.Data.Analytics;

public enum AnalyticsTimePeriod
{
    All,
    Day,
    Night
}

public sealed class AnalyticsService(
    IDbContextFactory<ApplicationDbContext> dbFactory)
{
    public async Task<AnalyticsData> GetAnalyticsAsync(
        int? semesterId = null,
        int? locationId = null,
        AnalyticsTimePeriod timePeriod = AnalyticsTimePeriod.All,
        DayOfWeek? selectedDay = null,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var query = db.Observations
            .AsNoTracking()
            .Where(o => o.Status == ObservationStatus.Completed);

        if (semesterId.HasValue)
            query = query.Where(o => o.SemesterId == semesterId.Value);

        if (locationId.HasValue)
            query = query.Where(o => o.LocationId == locationId.Value);

        var observations = await query
            .Select(o => new AnalyticsObservation
            {
                ScheduledDate = o.ScheduledDate,
                LocationName = o.Location != null ? o.Location.Name : "Unknown"
            })
            .ToListAsync(ct);

        if (timePeriod != AnalyticsTimePeriod.All)
        {
            observations = observations
                .Where(o => o.ScheduledDate.HasValue && PeriodOf(o.ScheduledDate.Value) == timePeriod)
                .ToList();
        }

        var datedObservations = observations
            .Where(o => o.ScheduledDate.HasValue)
            .ToList();

        var weekdayCounts = Enum.GetValues<DayOfWeek>()
            .Select(day => new AnalyticsCount
            {
                Label = day.ToString(),
                Count = datedObservations.Count(o =>
                    o.ScheduledDate!.Value.DayOfWeek == day)
            })
            .ToList();

        var hourlyObservations = selectedDay.HasValue
            ? datedObservations.Where(o =>
                o.ScheduledDate!.Value.DayOfWeek == selectedDay.Value)
            : [];

        var hourlyCounts = hourlyObservations
            .GroupBy(o => o.ScheduledDate!.Value.Hour)
            .OrderBy(g => g.Key)
            .Select(g => new AnalyticsCount
            {
                Label = DateTime.Today
                    .AddHours(g.Key)
                    .ToString("h tt"),
                Count = g.Count()
            })
            .ToList();

        var locationCounts = datedObservations
            .GroupBy(o => o.LocationName)
            .OrderByDescending(g => g.Count())
            .Select(g => new AnalyticsCount
            {
                Label = g.Key,
                Count = g.Count()
            })
            .ToList();

        var dayCount = datedObservations.Count(o => PeriodOf(o.ScheduledDate!.Value) == AnalyticsTimePeriod.Day);
        var nightCount = datedObservations.Count - dayCount;

        return new AnalyticsData
        {
            CompletedCount = observations.Count,
            ObservationsWithDateCount = datedObservations.Count,
            WeekdayCounts = weekdayCounts,
            HourlyCounts = hourlyCounts,
            LocationCounts = locationCounts,
            DayCount = dayCount,
            NightCount = nightCount
        };
    }

    // Night appointments start at 6 PM or later (6–8 PM, and 6–7 PM in the Library); day ones start
    // 9 AM–5 PM. Every start time falls in exactly one, so the two filters always add up to All,
    // including an appointment that starts between 5 and 6 PM or outside the usual hours.
    public static readonly TimeSpan NightStartsAt = TimeSpan.FromHours(18);

    public static AnalyticsTimePeriod PeriodOf(DateTime start) =>
        start.TimeOfDay >= NightStartsAt ? AnalyticsTimePeriod.Night : AnalyticsTimePeriod.Day;
}

public sealed class AnalyticsObservation
{
    public DateTime? ScheduledDate { get; set; }
    public string LocationName { get; set; } = "Unknown";
}

public sealed class AnalyticsCount
{
    public string Label { get; set; } = "";
    public int Count { get; set; }
}

public sealed class AnalyticsData
{
    public int CompletedCount { get; set; }
    public int ObservationsWithDateCount { get; set; }

    public int DayCount { get; set; }
    public int NightCount { get; set; }

    public List<AnalyticsCount> WeekdayCounts { get; set; } = [];
    public List<AnalyticsCount> HourlyCounts { get; set; } = [];
    public List<AnalyticsCount> LocationCounts { get; set; } = [];
}
