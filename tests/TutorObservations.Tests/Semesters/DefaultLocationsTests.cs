using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TutorObservations.Web.Data;

namespace TutorObservations.Tests.Semesters;

public sealed class DefaultLocationsTests : IDisposable
{
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestDbFactory factory;

    public DefaultLocationsTests()
    {
        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();
    }

    public void Dispose() => connection.Dispose();

    private async Task<List<string>> RunAsync(params string[] existing)
    {
        await using (var db = factory.CreateDbContext())
        {
            db.Locations.AddRange(existing.Select(name => new Location { Name = name }));
            await db.SaveChangesAsync();
            await DefaultLocations.AddMissingAsync(db);
        }
        await using var check = factory.CreateDbContext();
        return await check.Locations.OrderBy(l => l.Name).Select(l => l.Name).ToListAsync();
    }

    [Fact]
    public async Task An_empty_site_gets_both() =>
        Assert.Equal(["Eastway", "Tri Towers"], await RunAsync());

    [Fact]
    public async Task Running_again_adds_nothing()
    {
        await RunAsync();
        Assert.Equal(["Eastway", "Tri Towers"], await RunAsync());
    }

    [Fact]
    public async Task A_differently_written_location_is_not_duplicated() =>
        Assert.Equal(["CUE 112", "Eastway 102", "tri-towers"], await RunAsync("tri-towers", "Eastway 102", "CUE 112"));

    [Fact]
    public async Task Only_the_missing_one_is_added() =>
        Assert.Equal(["Eastway", "TriTowers"], await RunAsync("TriTowers"));
}
