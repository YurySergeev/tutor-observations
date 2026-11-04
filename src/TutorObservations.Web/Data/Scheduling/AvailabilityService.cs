using Microsoft.EntityFrameworkCore;

namespace TutorObservations.Web.Data.Scheduling;

// Weekly free blocks for an observer. Availability never blocks a claim: it only decides
// whether the calendar warns first, so a stale entry can never lock anyone out.
public class AvailabilityService(IDbContextFactory<ApplicationDbContext> factory)
{
    public async Task<List<ObserverAvailability>> ListAsync(int programAssistantId)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.ObserverAvailabilities
            .Where(a => a.ProgramAssistantId == programAssistantId)
            .OrderBy(a => a.Day).ThenBy(a => a.StartTime)
            .ToListAsync();
    }

    public async Task<SchedulingResult> AddAsync(int programAssistantId, DayOfWeek day, TimeOnly start, TimeOnly end)
    {
        if (end <= start)
        {
            return new SchedulingResult(false, "The end time must be after the start time.");
        }

        await using var db = await factory.CreateDbContextAsync();

        var sameDay = await db.ObserverAvailabilities
            .Where(a => a.ProgramAssistantId == programAssistantId && a.Day == day)
            .ToListAsync();

        // Half-open comparison, so blocks that touch end to end are not treated as overlapping.
        if (sameDay.Any(a => a.StartTime < end && start < a.EndTime))
        {
            return new SchedulingResult(false, "That overlaps a block you already have on this day.");
        }

        db.ObserverAvailabilities.Add(new ObserverAvailability
        {
            ProgramAssistantId = programAssistantId,
            Day = day,
            StartTime = start,
            EndTime = end,
        });
        await db.SaveChangesAsync();

        return new SchedulingResult(true, null);
    }

    public async Task RemoveAsync(int id)
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.ObserverAvailabilities.Where(a => a.Id == id).ExecuteDeleteAsync();
    }

    // True when the appointment sits wholly inside one saved block, or when none are saved at all.
    public async Task<bool> FitsAsync(int programAssistantId, DateTime startsAt, DateTime endsAt)
    {
        await using var db = await factory.CreateDbContextAsync();

        var blocks = await db.ObserverAvailabilities
            .Where(a => a.ProgramAssistantId == programAssistantId)
            .ToListAsync();

        if (blocks.Count == 0)
        {
            return true;
        }

        var start = TimeOnly.FromDateTime(startsAt);
        var end = TimeOnly.FromDateTime(endsAt);

        return blocks.Any(b => b.Day == startsAt.DayOfWeek && b.StartTime <= start && end <= b.EndTime);
    }
}
