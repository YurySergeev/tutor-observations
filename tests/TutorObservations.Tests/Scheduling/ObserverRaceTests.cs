using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using TutorObservations.Tests.Audit;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Scheduling;

namespace TutorObservations.Tests.Scheduling;

// Someone's first visit, opened in two tabs at the same moment: both try to create their observer row.
// Simulated by slipping the other tab's row in just before this save.
public sealed class ObserverRaceTests : IDisposable
{
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestDbFactory factory;
    private readonly OtherTabInterceptor otherTab = new();
    private readonly SchedulingService service;

    public ObserverRaceTests()
    {
        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection).AddInterceptors(otherTab).Options);
        var clock = new FakeTimeProvider();
        var audit = TestAudit.Log(factory, clock);
        service = new SchedulingService(factory, new SemesterService(factory, clock, audit), audit);

        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();
        db.Users.Add(new ApplicationUser { Id = "user-1", UserName = "dana@example.com", DisplayName = "Dana Reyes" });
        db.Users.Add(new ApplicationUser { Id = "user-2", UserName = "dave@example.com", DisplayName = "Dave Rossi" });
        db.SaveChanges();
    }

    public void Dispose() => connection.Dispose();

    [Fact]
    public async Task The_second_tab_uses_the_row_the_first_tab_made()
    {
        otherTab.Insert = "INSERT INTO ProgramAssistants (FirstName, LastName, Initials, ApplicationUserId) VALUES ('Dana', 'Reyes', 'DR', 'user-1')";

        var id = await service.GetOrCreateObserverIdAsync("user-1", "Dana Reyes");

        await using var db = factory.CreateDbContext();
        var row = Assert.Single(db.ProgramAssistants.Where(p => p.ApplicationUserId == "user-1"));
        Assert.Equal(row.ProgramAssistantId, id);
    }

    [Fact]
    public async Task Initials_taken_by_someone_else_at_the_same_moment_get_the_next_suffix()
    {
        otherTab.Insert = "INSERT INTO ProgramAssistants (FirstName, LastName, Initials, ApplicationUserId) VALUES ('Dave', 'Rossi', 'DR', 'user-2')";

        var id = await service.GetOrCreateObserverIdAsync("user-1", "Dana Reyes");

        await using var db = factory.CreateDbContext();
        Assert.Equal("DR2", db.ProgramAssistants.Single(p => p.ProgramAssistantId == id).Initials);
    }

    [Fact]
    public async Task One_login_account_cannot_have_two_observer_rows()
    {
        await using var db = factory.CreateDbContext();
        db.ProgramAssistants.Add(new ProgramAssistant { FirstName = "A", Initials = "A1", ApplicationUserId = "user-1" });
        db.ProgramAssistants.Add(new ProgramAssistant { FirstName = "B", Initials = "B1", ApplicationUserId = "user-1" });

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    // Runs Insert once, right before the first save that adds an observer row.
    private sealed class OtherTabInterceptor : SaveChangesInterceptor
    {
        public string? Insert { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Insert is { } sql && eventData.Context is { } context
                && context.ChangeTracker.Entries<ProgramAssistant>().Any(e => e.State == EntityState.Added))
            {
                Insert = null;
                await context.Database.ExecuteSqlRawAsync(sql, cancellationToken);
            }
            return await base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
