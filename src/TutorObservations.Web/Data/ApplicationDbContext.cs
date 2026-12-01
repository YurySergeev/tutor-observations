using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using TutorObservations.Web.Data.Audit;
using TutorObservations.Web.Data.Mail;

namespace TutorObservations.Web.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : IdentityDbContext<ApplicationUser>(options), IDataProtectionKeyContext
{
    // Stores the keys that protect login cookies, so users stay signed in when the hosted app restarts.
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public DbSet<Tutor> Tutors => Set<Tutor>();
    public DbSet<ProgramAssistant> ProgramAssistants => Set<ProgramAssistant>();
    public DbSet<Observation> Observations => Set<Observation>();
    public DbSet<ObservationForm> ObservationForms => Set<ObservationForm>();
    // Earlier versions of submitted forms that were changed afterwards.
    public DbSet<ObservationFormRevision> ObservationFormRevisions => Set<ObservationFormRevision>();
    public DbSet<EvalScore> EvalScores => Set<EvalScore>();
    public DbSet<Location> Locations => Set<Location>();
    public DbSet<Semester> Semesters => Set<Semester>();
    public DbSet<SemesterTutor> SemesterTutors => Set<SemesterTutor>();

    public DbSet<TaskAnswer> TaskAnswers => Set<TaskAnswer>();

    // Scheduling: sessions imported from the Navigate CSV, and observer free blocks.
    // A claim is an Observation with Status = Scheduled and TutoringSessionId set.
    public DbSet<TutoringSession> TutoringSessions => Set<TutoringSession>();
    public DbSet<ObserverAvailability> ObserverAvailabilities => Set<ObserverAvailability>();

    // Who did what and when. Append only; see AuditLog.
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    // Emails waiting to go, and the record of those that went. See EmailOutboxProcessor.
    public DbSet<OutboxEmail> OutboxEmails => Set<OutboxEmail>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<Tutor>().HasIndex(t => t.User).IsUnique();
        builder.Entity<Tutor>().HasIndex(t => new { t.LastName, t.FirstName });
        builder.Entity<ProgramAssistant>().HasIndex(p => p.Initials).IsUnique();
        builder.Entity<ProgramAssistant>()
            .HasOne(p => p.ApplicationUser).WithMany()
            .HasForeignKey(p => p.ApplicationUserId)
            .OnDelete(DeleteBehavior.SetNull);
        // One observer row per login account: settles two tabs creating it at once (SchedulingService).
        builder.Entity<ProgramAssistant>().HasIndex(p => p.ApplicationUserId)
            .IsUnique()
            .HasFilter("[ApplicationUserId] IS NOT NULL");
        builder.Entity<Location>().HasIndex(l => l.Name).IsUnique();
        builder.Entity<Semester>().HasIndex(s => s.Name).IsUnique();

        // Deleting a tutor takes them off every roster with them.
        builder.Entity<SemesterTutor>(r =>
        {
            r.HasKey(x => new { x.SemesterId, x.TutorId });
            r.HasIndex(x => x.TutorId);
            r.HasOne(x => x.Semester).WithMany().HasForeignKey(x => x.SemesterId).OnDelete(DeleteBehavior.Cascade);
            r.HasOne(x => x.Tutor).WithMany().HasForeignKey(x => x.TutorId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Observation>(o =>
        {
            // Stored as text ("Completed", "InPerson") so the table is readable in SQL tools.
            o.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            o.Property(x => x.MeetingType).HasConversion<string>().HasMaxLength(20);
            o.Property(x => x.AppointmentType).HasConversion<string>().HasMaxLength(20);

            o.HasOne(x => x.ProgramAssistant).WithMany(p => p.Observations)
                .HasForeignKey(x => x.ProgramAssistantId)
                .OnDelete(DeleteBehavior.SetNull);
            o.HasOne(x => x.Tutor).WithMany(t => t.Observations)
                .HasForeignKey(x => x.TutorId);

            // Weekly schedule and tracking views filter by date, then location.
            o.HasIndex(x => new { x.ScheduledDate, x.LocationId });
            o.HasIndex(x => new { x.TutorId, x.ScheduledDate });

            // Business rule: at most one Observation 1 and one Observation 2 per tutor per semester.
            o.HasIndex(x => new { x.TutorId, x.SemesterId, x.ObservationNumber })
                .IsUnique()
                .HasFilter("[ObservationNumber] IS NOT NULL AND [SemesterId] IS NOT NULL");

            // Claim races are settled by these two. Status is stored as text, so the filter
            // matches 'Scheduled' rather than an ordinal. Cancelling or marking a no-show
            // leaves the filter and frees both the appointment and the tutor.
            o.HasIndex(x => x.TutoringSessionId)
                .IsUnique()
                .HasFilter("[Status] = 'Scheduled' AND [TutoringSessionId] IS NOT NULL");
            // Scoped to claims (TutoringSessionId set). Observations imported from the old
            // workbook can legitimately have several scheduled rows per tutor across semesters,
            // so this backstop only covers rows the scheduler created. The full
            // one-in-flight-per-tutor rule lives in SchedulingRules.
            o.HasIndex(x => x.TutorId)
                .IsUnique()
                .HasFilter("[Status] = 'Scheduled' AND [TutoringSessionId] IS NOT NULL");

            o.HasOne(x => x.TutoringSession).WithMany()
                .HasForeignKey(x => x.TutoringSessionId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // One form per observation (class diagram: Observation 1 -- 0..1 ObservationForm).
        builder.Entity<ObservationForm>()
            .HasOne(f => f.Observation).WithOne(o => o.Form)
            .HasForeignKey<ObservationForm>(f => f.ObservationId)
            .OnDelete(DeleteBehavior.Cascade);
        // A form's earlier versions go with it.
        builder.Entity<ObservationFormRevision>()
            .HasOne(r => r.ObservationForm).WithMany()
            .HasForeignKey(r => r.ObservationFormId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Entity<EvalScore>()
            .HasIndex(s => new { s.ObservationFormId, s.Category }).IsUnique();

        builder.Entity<TutoringSession>().HasIndex(s => s.ExternalKey).IsUnique();
        builder.Entity<TutoringSession>().HasIndex(s => s.StartsAt);

        builder.Entity<ObserverAvailability>()
            .HasOne(a => a.ProgramAssistant).WithMany()
            .HasForeignKey(a => a.ProgramAssistantId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Entity<ObserverAvailability>()
            .HasIndex(a => new { a.ProgramAssistantId, a.Day });

        builder.Entity<AuditEntry>(e =>
        {
            e.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(10);
            // The Activity page: newest first, one person's actions, one thing's history, one kind of action.
            e.HasIndex(x => x.OccurredAt);
            e.HasIndex(x => new { x.UserId, x.OccurredAt });
            e.HasIndex(x => new { x.EntityType, x.EntityId });
            e.HasIndex(x => x.Action);
        });

        builder.Entity<OutboxEmail>(e =>
        {
            // Stored as text, like Observation.Status, so the table reads well in SQL tools.
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            // The sender takes the oldest due email, and counts the last hour's attempts.
            e.HasIndex(x => new { x.Status, x.NextAttemptAt });
            e.HasIndex(x => x.LastAttemptAt);
            // At most one waiting email per user, even when two requests queue at once.
            e.HasIndex(x => x.UserId).IsUnique().HasFilter("[Status] = 'Pending'").HasDatabaseName("IX_OutboxEmails_UserId_OnePending");
        });
    }
}
