using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace TutorObservations.Web.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : IdentityDbContext<ApplicationUser>(options), IDataProtectionKeyContext
{
    // Stores the keys that protect login cookies, so users stay signed in when the hosted app restarts.
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    // Flat table for the Observation page (mirrors the Excel tracking sheet).
    public DbSet<TutorObservation> TutorObservations => Set<TutorObservation>();

    // The observation form and its rubric ratings.
    public DbSet<ObservationForm> ObservationForms => Set<ObservationForm>();
    public DbSet<EvalScore> EvalScores => Set<EvalScore>();

    public DbSet<TaskAnswer> TaskAnswers => Set<TaskAnswer>();

    // Scheduling: sessions imported from the Navigate CSV, observer free blocks, and claims.
    public DbSet<TutoringSession> TutoringSessions => Set<TutoringSession>();
    public DbSet<ObserverAvailability> ObserverAvailabilities => Set<ObserverAvailability>();
    public DbSet<ObservationClaim> ObservationClaims => Set<ObservationClaim>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        // A tutor can have only one Observation 1 and one Observation 2.
        builder.Entity<ObservationForm>()
            .HasIndex(f => new { f.TutorId, f.ObservationNumber })
            .IsUnique();

        builder.Entity<TutoringSession>().HasIndex(s => s.ExternalKey).IsUnique();
        builder.Entity<TutoringSession>().HasIndex(s => s.StartsAt);

        // "No double booking": only one active claim per session, and one open claim per tutor.
        // A cancelled or no-show claim frees the session again.
        builder.Entity<ObservationClaim>()
            .HasIndex(c => c.TutoringSessionId).IsUnique().HasFilter("[Status] = 'Scheduled'");
        builder.Entity<ObservationClaim>()
            .HasIndex(c => c.TutorId).IsUnique().HasFilter("[Status] = 'Scheduled'");
    }
}