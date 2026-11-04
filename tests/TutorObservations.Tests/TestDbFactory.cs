using Microsoft.EntityFrameworkCore;
using TutorObservations.Web.Data;

namespace TutorObservations.Tests;

// Hands out contexts over one SQLite in-memory connection, so every test class can share
// the harness instead of nesting its own copy.
internal sealed class TestDbFactory(DbContextOptions<ApplicationDbContext> options)
    : IDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext() => new(options);
}
