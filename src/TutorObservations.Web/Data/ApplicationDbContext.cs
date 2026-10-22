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

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        // A tutor can have only one Observation 1 and one Observation 2.
        builder.Entity<ObservationForm>()
            .HasIndex(f => new { f.TutorId, f.ObservationNumber })
            .IsUnique();
    }

    // Add the app's other tables here (Location, Semester, task answers...).
}