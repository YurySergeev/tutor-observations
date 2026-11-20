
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

        // Apply the Day/Night filter after retrieving the location names.
        // This lets us use different nighttime hours for the Library.
        if (timePeriod != AnalyticsTimePeriod.All)
        {
            observations = observations
                .Where(o => o.ScheduledDate.HasValue)
                .Where(o =>
                {
                    var period = GetTimePeriod(
                        o.ScheduledDate!.Value,
                        o.LocationName);

                    return period == timePeriod;
                })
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

        var dayCount = datedObservations.Count(o =>
            GetTimePeriod(o.ScheduledDate!.Value, o.LocationName)
                == AnalyticsTimePeriod.Day);

        var nightCount = datedObservations.Count(o =>
            GetTimePeriod(o.ScheduledDate!.Value, o.LocationName)
                == AnalyticsTimePeriod.Night);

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

    private static AnalyticsTimePeriod GetTimePeriod(
        DateTime scheduledDate,
        string locationName)
    {
        var time = scheduledDate.TimeOfDay;

        // Day appointments start between 9:00 AM and 5:00 PM.
        if (time >= TimeSpan.FromHours(9) &&
            time <= TimeSpan.FromHours(17))
        {
            return AnalyticsTimePeriod.Day;
        }

        // Library appointments can start between 6:00 PM and 7:00 PM.
        var isLibrary = locationName.Contains(
            "Library",
            StringComparison.OrdinalIgnoreCase);

        var lastNightStart = isLibrary
            ? TimeSpan.FromHours(19)
            : TimeSpan.FromHours(20);

        // Other locations can have appointments starting through 8:00 PM.
        if (time >= TimeSpan.FromHours(18) && time <= lastNightStart)
        {
            return AnalyticsTimePeriod.Night;
        }

        return AnalyticsTimePeriod.All;
    }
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
