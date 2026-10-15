using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace TutorObservations.Web.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : IdentityDbContext<ApplicationUser>(options), IDataProtectionKeyContext
{
    // Stores the keys that protect login cookies, so users stay signed in when the hosted app restarts.
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    // Add the app's tables here (Tutor, Observation, ObservationForm, Location, Semester).
    public DbSet<Tutor> Tutors => Set<Tutor>();
    public DbSet<Observation> Observations => Set<Observation>();
    public DbSet<ObservationForm> ObservationForms
        => Set<ObservationForm>();
    public DbSet<Location> Locations => Set<Location>();
    public DbSet<Semester> Semesters => Set<Semester>();
}
