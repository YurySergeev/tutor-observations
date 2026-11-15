using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using TutorObservations.Tests.Audit;
using TutorObservations.Web.Data;

namespace TutorObservations.Tests.Semesters;

public class SemesterServiceTests : IDisposable
{
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly FailingInsertInterceptor interceptor = new();
    private readonly TestDbFactory factory;
    // Starts early because a FakeTimeProvider cannot be moved backwards.
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly SemesterService service;

    public SemesterServiceTests()
    {
        connection.Open();
        factory = new TestDbFactory(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(interceptor)
            .Options);
        clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        service = new SemesterService(factory, clock, TestAudit.Log(factory, clock));

        using var db = factory.CreateDbContext();
        db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        connection.Dispose();
        GC.SuppressFinalize(this);
    }

    private void SetToday(DateTime day) => clock.SetUtcNow(new DateTimeOffset(day.AddHours(12), TimeSpan.Zero));

    private void Seed(params Semester[] semesters)
    {
        using var db = factory.CreateDbContext();
        db.Semesters.AddRange(semesters);
        db.SaveChanges();
    }

    private static Semester Fall2026 => new()
    {
        SemesterId = 1, Name = "Fall 2026", StartDate = new DateTime(2026, 8, 24), EndDate = new DateTime(2026, 12, 12),
    };

    private static Semester Spring2027 => new()
    {
        SemesterId = 2, Name = "Spring 2027", StartDate = new DateTime(2027, 1, 19), EndDate = new DateTime(2027, 5, 8),
    };

    // ---- Which semester is current ---------------------------------------------------------

    [Fact]
    public async Task The_current_semester_is_the_one_containing_today()
    {
        Seed(Fall2026, Spring2027);
        SetToday(new DateTime(2027, 2, 1));

        Assert.Equal("Spring 2027", (await service.CurrentAsync())?.Name);
    }

    [Fact]
    public async Task Between_semesters_the_most_recent_one_that_started_is_current()
    {
        Seed(Fall2026, Spring2027);
        SetToday(new DateTime(2026, 12, 28)); // winter break

        Assert.Equal("Fall 2026", (await service.CurrentAsync())?.Name);
    }

    [Fact]
    public async Task Before_any_semester_starts_the_latest_one_is_current()
    {
        Seed(Fall2026, Spring2027);
        SetToday(new DateTime(2026, 6, 1));

        Assert.Equal("Spring 2027", (await service.CurrentAsync())?.Name);
    }

    [Fact]
    public async Task With_no_semesters_there_is_no_current_semester()
    {
        Assert.Null(await service.CurrentAsync());
    }

    [Fact]
    public async Task A_semester_is_found_for_a_date_on_its_last_day()
    {
        Seed(Fall2026, Spring2027);

        Assert.Equal("Fall 2026", (await service.ForDateAsync(new DateTime(2026, 12, 12, 15, 0, 0)))?.Name);
    }

    [Fact]
    public async Task The_list_marks_the_current_semester_and_counts_its_observations()
    {
        Seed(Fall2026, Spring2027);
        SetToday(new DateTime(2026, 10, 15));
        await using (var db = factory.CreateDbContext())
        {
            db.Tutors.Add(new Tutor { TutorId = 1, LastName = "Tutor", User = "tutor" });
            db.Observations.AddRange(
                new Observation { TutorId = 1, SemesterId = 1 },
                new Observation { TutorId = 1, SemesterId = 1 });
            await db.SaveChangesAsync();
        }

        var rows = await service.ListAsync();

        Assert.Equal(["Spring 2027", "Fall 2026"], rows.Select(r => r.Name));
        var fall = rows.Single(r => r.Name == "Fall 2026");
        Assert.True(fall.IsCurrent);
        Assert.Equal(2, fall.ObservationCount);
        Assert.False(rows.Single(r => r.Name == "Spring 2027").IsCurrent);
    }

    // ---- Create and update -----------------------------------------------------------------

    [Fact]
    public async Task A_valid_semester_is_created_with_dates_only()
    {
        var result = await service.CreateAsync("  Spring 2027 ", new DateTime(2027, 1, 19, 9, 30, 0), new DateTime(2027, 5, 8));

        Assert.True(result.Success, result.Error);
        await using var db = factory.CreateDbContext();
        var saved = await db.Semesters.SingleAsync();
        Assert.Equal(result.SemesterId, saved.SemesterId);
        Assert.Equal("Spring 2027", saved.Name);
        Assert.Equal(new DateTime(2027, 1, 19), saved.StartDate);
    }

    [Theory]
    [InlineData("", "2027-01-19", "2027-05-08", "name")]
    [InlineData("Spring 2027", "2027-05-08", "2027-01-19", "end date")]
    [InlineData("Spring 2027", "2027-01-19", "2027-01-19", "end date")]
    [InlineData("fall 2026", "2027-01-19", "2027-05-08", "already")]
    [InlineData("Winter 2026", "2026-12-12", "2027-01-10", "overlap")]
    [InlineData("Summer 2026", "2026-05-01", "2026-08-24", "overlap")]
    public async Task Invalid_semesters_are_refused(string name, string start, string end, string errorMentions)
    {
        Seed(Fall2026);

        var result = await service.CreateAsync(name, DateTime.Parse(start), DateTime.Parse(end));

        Assert.False(result.Success);
        Assert.Contains(errorMentions, result.Error, StringComparison.OrdinalIgnoreCase);
        await using var db = factory.CreateDbContext();
        Assert.Equal(1, await db.Semesters.CountAsync());
    }

    [Fact]
    public async Task A_semester_may_start_the_day_after_another_ends()
    {
        Seed(Fall2026);

        var result = await service.CreateAsync("Winter 2026", new DateTime(2026, 12, 13), new DateTime(2027, 1, 10));

        Assert.True(result.Success, result.Error);
    }

    [Fact]
    public async Task Updating_a_semester_does_not_count_it_as_overlapping_itself()
    {
        Seed(Fall2026, Spring2027);

        var result = await service.UpdateAsync(1, "Fall 2026", new DateTime(2026, 8, 20), new DateTime(2026, 12, 18));

        Assert.True(result.Success, result.Error);
        await using var db = factory.CreateDbContext();
        var fall = await db.Semesters.SingleAsync(s => s.SemesterId == 1);
        Assert.Equal(new DateTime(2026, 8, 20), fall.StartDate);
        Assert.Equal(new DateTime(2026, 12, 18), fall.EndDate);
    }

    [Fact]
    public async Task Updating_into_another_semesters_dates_or_name_is_refused()
    {
        Seed(Fall2026, Spring2027);

        var overlap = await service.UpdateAsync(1, "Fall 2026", new DateTime(2026, 8, 24), new DateTime(2027, 1, 20));
        var duplicate = await service.UpdateAsync(1, "Spring 2027", new DateTime(2026, 8, 24), new DateTime(2026, 12, 12));

        Assert.False(overlap.Success);
        Assert.False(duplicate.Success);
        await using var db = factory.CreateDbContext();
        Assert.Equal(new DateTime(2026, 12, 12), (await db.Semesters.SingleAsync(s => s.SemesterId == 1)).EndDate);
    }

    [Fact]
    public async Task Updating_a_semester_that_does_not_exist_is_refused()
    {
        var result = await service.UpdateAsync(99, "Fall 2026", new DateTime(2026, 8, 24), new DateTime(2026, 12, 12));

        Assert.False(result.Success);
    }

    // ---- Starting a new semester -----------------------------------------------------------

    private void SeedRoster()
    {
        Seed(Fall2026);
        using var db = factory.CreateDbContext();
        db.Tutors.AddRange(
            new Tutor { TutorId = 1, LastName = "New", FirstName = "One", User = "new1", Status = "New" },
            new Tutor { TutorId = 2, LastName = "New", FirstName = "Two", User = "new2", Status = "New" },
            new Tutor { TutorId = 3, LastName = "Returning", User = "ret", Status = null },
            new Tutor { TutorId = 4, LastName = "Assistant", User = "pa", Status = "PA" });
        db.Observations.Add(new Observation
        {
            TutorId = 1, SemesterId = 1, ObservationNumber = 1, Status = ObservationStatus.Completed,
            CompletedDate = new DateTime(2026, 9, 10),
        });
        db.SaveChanges();
    }

    [Fact]
    public async Task Starting_a_new_semester_turns_new_tutors_into_returning_ones_only()
    {
        SeedRoster();
        Assert.Equal(2, await service.NewTutorCountAsync());

        var result = await service.StartNewSemesterAsync("Spring 2027", new DateTime(2027, 1, 19), new DateTime(2027, 5, 8));

        Assert.True(result.Success, result.Error);
        Assert.Equal(2, result.TutorsMadeReturning);
        await using var db = factory.CreateDbContext();
        var statuses = await db.Tutors.OrderBy(t => t.TutorId).Select(t => t.Status).ToListAsync();
        Assert.Equal([null, null, null, "PA"], statuses);
        Assert.Equal(0, await service.NewTutorCountAsync());

        // Nothing is deleted, and the old observation stays in the old semester.
        Assert.Equal(2, await db.Semesters.CountAsync());
        var old = await db.Observations.SingleAsync();
        Assert.Equal(1, old.SemesterId);
        Assert.Equal(1, old.ObservationNumber);
    }

    [Fact]
    public async Task Starting_a_new_semester_with_overlapping_dates_changes_nothing()
    {
        SeedRoster();

        var result = await service.StartNewSemesterAsync("Spring 2027", new DateTime(2026, 12, 1), new DateTime(2027, 5, 8));

        Assert.False(result.Success);
        Assert.Contains("overlap", result.Error, StringComparison.OrdinalIgnoreCase);
        await using var db = factory.CreateDbContext();
        Assert.Equal(1, await db.Semesters.CountAsync());
        Assert.Equal(2, await db.Tutors.CountAsync(t => t.Status == "New"));
    }

    [Fact]
    public async Task Starting_a_new_semester_is_all_or_nothing()
    {
        SeedRoster();
        // The tutor update runs first; the semester insert then fails at the database.
        interceptor.FailInsertsInto = "Semesters";

        var result = await service.StartNewSemesterAsync("Spring 2027", new DateTime(2027, 1, 19), new DateTime(2027, 5, 8));

        interceptor.FailInsertsInto = null;
        Assert.False(result.Success);
        await using var db = factory.CreateDbContext();
        Assert.Equal(1, await db.Semesters.CountAsync());
        Assert.Equal(2, await db.Tutors.CountAsync(t => t.Status == "New"));
    }

    // Simulates the database rejecting an insert after earlier statements in the same transaction ran.
    private sealed class FailingInsertInterceptor : DbCommandInterceptor
    {
        public string? FailInsertsInto { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (FailInsertsInto is { } table && command.CommandText.Contains($"INSERT INTO \"{table}\""))
            {
                throw new DbUpdateException("Simulated failure.");
            }
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
