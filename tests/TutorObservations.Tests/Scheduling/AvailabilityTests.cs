using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TutorObservations.Tests.Audit;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Scheduling;

namespace TutorObservations.Tests.Scheduling;

public class AvailabilityTests : IDisposable
{
    // 3 November 2026 is a Tuesday, 4 November a Wednesday.
    private static readonly DateTime Tuesday = new(2026, 11, 3);
    private static readonly DateTime Wednesday = new(2026, 11, 4);

    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestDbFactory factory;
    private readonly AvailabilityService service;

    public AvailabilityTests()
    {
        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        service = new AvailabilityService(factory, TestAudit.Log(factory, TimeProvider.System));

        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();
        db.ProgramAssistants.Add(new ProgramAssistant { ProgramAssistantId = 5, FirstName = "Pat", LastName = "Observer", Initials = "PO" });
        db.SaveChanges();
    }

    public void Dispose()
    {
        connection.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task A_block_must_end_after_it_starts()
    {
        var result = await service.AddAsync(5, DayOfWeek.Monday, new TimeOnly(14, 0), new TimeOnly(13, 0));

        Assert.False(result.Success);
    }

    [Fact]
    public async Task Blocks_on_the_same_day_may_not_overlap()
    {
        Assert.True((await service.AddAsync(5, DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(12, 0))).Success);

        var overlapping = await service.AddAsync(5, DayOfWeek.Monday, new TimeOnly(11, 0), new TimeOnly(13, 0));
        Assert.False(overlapping.Success);

        // Touching end to end is fine.
        var adjacent = await service.AddAsync(5, DayOfWeek.Monday, new TimeOnly(12, 0), new TimeOnly(14, 0));
        Assert.True(adjacent.Success);

        // A different day is unaffected.
        Assert.True((await service.AddAsync(5, DayOfWeek.Tuesday, new TimeOnly(11, 0), new TimeOnly(13, 0))).Success);
    }

    [Fact]
    public async Task A_session_fits_only_inside_a_block_on_the_same_day()
    {
        await service.AddAsync(5, DayOfWeek.Tuesday, new TimeOnly(9, 0), new TimeOnly(12, 0));

        Assert.True(await service.FitsAsync(5, Tuesday.AddHours(10), Tuesday.AddHours(11)));
        // Runs past the end of the block.
        Assert.False(await service.FitsAsync(5, Tuesday.AddHours(11).AddMinutes(30), Tuesday.AddHours(12).AddMinutes(30)));
        // Starts before the block opens.
        Assert.False(await service.FitsAsync(5, Tuesday.AddHours(8), Tuesday.AddHours(10)));
        // No block on Wednesday.
        Assert.False(await service.FitsAsync(5, Wednesday.AddHours(10), Wednesday.AddHours(11)));
    }

    [Fact]
    public async Task No_blocks_saved_means_everything_fits_so_nobody_is_nagged()
    {
        Assert.True(await service.FitsAsync(5, Tuesday.AddHours(10), Tuesday.AddHours(11)));
    }

    [Fact]
    public async Task Blocks_can_be_listed_and_removed()
    {
        await service.AddAsync(5, DayOfWeek.Wednesday, new TimeOnly(13, 0), new TimeOnly(15, 0));
        await service.AddAsync(5, DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(10, 0));

        var blocks = await service.ListAsync(5);
        Assert.Equal(2, blocks.Count);
        // Ordered by day, so Monday comes before Wednesday.
        Assert.Equal(DayOfWeek.Monday, blocks[0].Day);

        Assert.True((await service.RemoveAsync(blocks[0].Id, programAssistantId: 5)).Success);
        Assert.Single(await service.ListAsync(5));
    }

    [Fact]
    public async Task Nobody_can_remove_another_observers_block()
    {
        await service.AddAsync(5, DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(12, 0));
        var block = (await service.ListAsync(5)).Single();

        var result = await service.RemoveAsync(block.Id, programAssistantId: 6);

        Assert.False(result.Success);
        Assert.Equal("You can only remove your own availability.", result.Error);
        Assert.Single(await service.ListAsync(5));
    }

    [Fact]
    public async Task Removing_a_block_that_is_already_gone_is_fine()
    {
        Assert.True((await service.RemoveAsync(12345, programAssistantId: 5)).Success);
    }
}
