using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Tests.Tracking;

public class TutorSearchServiceTests : IDisposable
{
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TutorSearchService search;

    public TutorSearchServiceTests()
    {
        connection.Open();
        var factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        search = new TutorSearchService(factory);

        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();
        db.Tutors.AddRange(
            new Tutor { LastName = "Okafor", FirstName = "Dami", User = "dokafor1" },
            new Tutor { LastName = "Adamou", FirstName = "Zara", User = "zadamou", Status = "New" },
            new Tutor { LastName = "Lindqvist", FirstName = "Ada", User = "alindqvi" },
            new Tutor { LastName = "Helper", FirstName = "Hana", User = "hhelper", Status = "PA" });
        db.SaveChanges();
    }

    public void Dispose()
    {
        connection.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task<string[]> Found(string? text, int max = 8) =>
        (await search.SearchAsync(text, max)).Select(t => t.LastName).ToArray();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" a ")]
    public async Task Nothing_is_searched_for_under_two_letters(string? text) => Assert.Empty(await Found(text));

    [Fact]
    public async Task Any_case_matches_on_every_database()
    {
        // SQLite compares case-sensitively; matching happens in memory, so it does not matter here.
        Assert.Equal(["Okafor"], await Found("OKAFOR"));
        Assert.Equal(["Okafor"], await Found("dokafor"));
    }

    [Fact]
    public async Task It_finds_the_same_people_as_the_lookup_on_statistics()
    {
        Assert.Equal(["Okafor"], await Found("Dami Okafor"));
        Assert.Equal(["Okafor"], await Found("Okafor, D"));
        // "ada" is in Adamou, zadamou and Ada; sorted by last name.
        Assert.Equal(["Adamou", "Lindqvist"], await Found("ada"));
    }

    [Fact]
    public async Task Results_are_capped_and_carry_what_the_list_shows()
    {
        // "ad" matches two tutors; only one is asked for.
        Assert.Equal(["Adamou"], await Found("ad", max: 1));

        var hana = Assert.Single(await search.SearchAsync("hhelper"));
        Assert.Equal(("Hana", "Helper", "hhelper", "PA"), (hana.FirstName, hana.LastName, hana.User, hana.Status));
        Assert.True(hana.TutorId > 0);
    }
}
