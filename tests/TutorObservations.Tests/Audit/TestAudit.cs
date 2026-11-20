using Microsoft.EntityFrameworkCore;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Audit;

namespace TutorObservations.Tests.Audit;

// A signed-in user for tests, without a circuit or a request.
internal sealed class FixedCurrentUser(AuditActor actor, string? ipAddress = null) : ICurrentUser
{
    public AuditActor Actor { get; set; } = actor;

    public Task<AuditActor> GetAsync() => Task.FromResult(Actor);

    public string? IpAddress { get; set; } = ipAddress;
}

internal static class TestAudit
{
    public static readonly AuditActor Pa = new("user-pa", "pa@example.com", Roles.ProgramAssistant);
    public static readonly AuditActor Ga = new("user-ga", "ga@example.com", Roles.GraduateAssistant);

    // The real AuditLog over the test database, so a test can read back what was written.
    public static AuditLog Log(IDbContextFactory<ApplicationDbContext> factory, TimeProvider clock, AuditActor? actor = null) =>
        new(factory, clock, new FixedCurrentUser(actor ?? Pa));

    public static List<AuditEntry> Entries(IDbContextFactory<ApplicationDbContext> factory)
    {
        using var db = factory.CreateDbContext();
        return db.AuditEntries.AsNoTracking().OrderBy(e => e.AuditEntryId).ToList();
    }
}
