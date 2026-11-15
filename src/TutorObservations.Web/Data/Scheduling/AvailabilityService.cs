using Microsoft.EntityFrameworkCore;
using TutorObservations.Web.Data.Audit;

namespace TutorObservations.Web.Data.Scheduling;

// Weekly free blocks for an observer. Availability never blocks a claim: it only decides
// whether the calendar warns first, so a stale entry can never lock anyone out.
public class AvailabilityService(IDbContextFactory<ApplicationDbContext> factory, AuditLog audit)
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
        var block = Describe(day, start, end);
        if (end <= start)
        {
            return await RefuseAsync(block, "The end time must be after the start time.");
        }

        await using var db = await factory.CreateDbContextAsync();

        var sameDay = await db.ObserverAvailabilities
            .Where(a => a.ProgramAssistantId == programAssistantId && a.Day == day)
            .ToListAsync();

        // Half-open comparison, so blocks that touch end to end are not treated as overlapping.
        if (sameDay.Any(a => a.StartTime < end && start < a.EndTime))
        {
            return await RefuseAsync(block, "That overlaps a block you already have on this day.");
        }

        var added = new ObserverAvailability
        {
            ProgramAssistantId = programAssistantId,
            Day = day,
            StartTime = start,
            EndTime = end,
        };
        db.ObserverAvailabilities.Add(added);
        var entry = await audit.AddAsync(db, new AuditRecord(AuditActions.AvailabilityAdd, $"Added availability: {block}",
            EntityType: nameof(ObserverAvailability)));
        await db.SaveChangesAsync();
        await AuditLog.SetEntityIdAsync(db, entry, added.Id);

        return new SchedulingResult(true, null);
    }

    // Only the observer the block belongs to may remove it. The check is here, where the work is
    // done, so the page offering only your own blocks is not the only thing standing in the way.
    // A block that is already gone counts as removed.
    public async Task<SchedulingResult> RemoveAsync(int id, int programAssistantId)
    {
        await using var db = await factory.CreateDbContextAsync();
        var block = await db.ObserverAvailabilities.FirstOrDefaultAsync(a => a.Id == id);
        if (block is null)
        {
            return new SchedulingResult(true, null);
        }
        if (block.ProgramAssistantId != programAssistantId)
        {
            const string notYours = "You can only remove your own availability.";
            await audit.RecordAsync(new AuditRecord(AuditActions.AvailabilityRemove,
                $"{Describe(block.Day, block.StartTime, block.EndTime)}: {notYours}", AuditOutcome.Refused,
                nameof(ObserverAvailability), id.ToString()));
            return new SchedulingResult(false, notYours);
        }

        db.ObserverAvailabilities.Remove(block);
        await audit.AddAsync(db, new AuditRecord(AuditActions.AvailabilityRemove,
            $"Removed availability: {Describe(block.Day, block.StartTime, block.EndTime)}",
            EntityType: nameof(ObserverAvailability), EntityId: id.ToString()));
        await db.SaveChangesAsync();
        return new SchedulingResult(true, null);
    }

    private async Task<SchedulingResult> RefuseAsync(string block, string reason)
    {
        await audit.RecordAsync(new AuditRecord(AuditActions.AvailabilityAdd, $"{block}: {reason}", AuditOutcome.Refused,
            nameof(ObserverAvailability)));
        return new SchedulingResult(false, reason);
    }

    // "Monday 9:00 AM – 12:00 PM"
    private static string Describe(DayOfWeek day, TimeOnly start, TimeOnly end) =>
        $"{day} {start:h:mm tt} – {end:h:mm tt}";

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
