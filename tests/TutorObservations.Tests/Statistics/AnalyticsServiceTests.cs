using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Analytics;

namespace TutorObservations.Tests.Statistics;

public sealed class AnalyticsServiceTests : IDisposable
{
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestDbFactory factory;
    private readonly AnalyticsService analytics;

    public AnalyticsServiceTests()
    {
        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        analytics = new AnalyticsService(factory);

        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();
        db.Tutors.Add(new Tutor { TutorId = 1, LastName = "Tester", FirstName = "Ann", User = "atester" });
        db.Locations.Add(new Location { LocationId = 1, Name = "Library 2nd Floor" });
        db.SaveChanges();
    }

    public void Dispose() => connection.Dispose();

    [Theory]
    [InlineData(9, 0, AnalyticsTimePeriod.Day)]
    [InlineData(17, 0, AnalyticsTimePeriod.Day)]
    [InlineData(17, 30, AnalyticsTimePeriod.Day)]  // between the usual day and night starts
    [InlineData(8, 0, AnalyticsTimePeriod.Day)]    // earlier than usual
    [InlineData(18, 0, AnalyticsTimePeriod.Night)]
    [InlineData(19, 30, AnalyticsTimePeriod.Night)]
    [InlineData(21, 0, AnalyticsTimePeriod.Night)] // later than usual
    public void Every_start_time_is_day_or_night(int hour, int minute, AnalyticsTimePeriod expected) =>
        Assert.Equal(expected, AnalyticsService.PeriodOf(new DateTime(2026, 11, 2, hour, minute, 0)));

    [Fact]
    public async Task Day_and_night_add_up_to_all_appointments()
    {
        using (var db = factory.CreateDbContext())
        {
            foreach (var (hour, minute) in new[] { (9, 0), (17, 30), (18, 0), (19, 30) })
            {
                db.Observations.Add(new Observation
                {
                    TutorId = 1,
                    LocationId = 1,
                    Status = ObservationStatus.Completed,
                    ScheduledDate = new DateTime(2026, 11, 2, hour, minute, 0),
                });
            }
            db.SaveChanges();
        }

        var all = await analytics.GetAnalyticsAsync();
        var day = await analytics.GetAnalyticsAsync(timePeriod: AnalyticsTimePeriod.Day);
        var night = await analytics.GetAnalyticsAsync(timePeriod: AnalyticsTimePeriod.Night);

        Assert.Equal(4, all.CompletedCount);
        Assert.Equal((2, 2), (all.DayCount, all.NightCount));
        Assert.Equal(2, day.CompletedCount);
        Assert.Equal(2, night.CompletedCount);
    }
}
