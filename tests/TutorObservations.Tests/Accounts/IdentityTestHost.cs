using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using TutorObservations.Tests.Audit;
using TutorObservations.Tests.Mail;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Accounts;
using TutorObservations.Web.Data.Administration;
using TutorObservations.Web.Data.Audit;
using TutorObservations.Web.Data.Mail;

namespace TutorObservations.Tests.Accounts;

// Identity, the audit log, the outbox and (from Task 7) UserAccountService wired as in Program.cs, over SQLite in
// memory, with a fake clock, a fake mail transport and a GA signed in.
internal sealed class IdentityTestHost : IDisposable
{
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly ServiceProvider services;
    private readonly List<IServiceScope> scopes = [];
    private readonly IServiceScope usersScope;

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 11, 18, 15, 0, 0, TimeSpan.Zero));
    public FakeMailTransport Mail { get; } = new();
    public FixedCurrentUser CurrentUser { get; } = new(TestAudit.Ga);
    public EmailOptions Email { get; } = new()
    {
        Provider = EmailOptions.ProviderLog,
        AppBaseUrl = "https://tutorobs.example/",
        MaxPerMinute = 5,
        MaxPerHour = 10,
        MaxAttempts = 3,
    };

    // Emails whose account creation throws, to test a failure part-way through a bulk add.
    public HashSet<string> FailCreateFor { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IdentityTestHost(bool emailOn = true)
    {
        connection.Open();

        var s = new ServiceCollection();
        s.AddLogging();
        s.AddDataProtection().UseEphemeralDataProtectionProvider();
        s.AddDbContextFactory<ApplicationDbContext>(o => o.UseSqlite(connection));
        s.AddIdentityCore<ApplicationUser>(o =>
            {
                o.User.RequireUniqueEmail = true;
                o.Password.RequiredLength = 10;
            })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddDefaultTokenProviders();

        // Replaces the UserManager registered above with one that can be told to fail.
        s.AddSingleton(FailCreateFor);
        s.AddScoped<UserManager<ApplicationUser>, FailingUserManager>();

        s.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromDays(3)); // as Program.cs
        s.AddSingleton<TimeProvider>(Clock);
        s.AddSingleton<ICurrentUser>(CurrentUser);
        s.AddSingleton(Options.Create(Email));
        s.AddSingleton(new EmailFeature(emailOn));
        s.AddSingleton<OutboxSignal>();
        s.AddSingleton<IMailTransport>(Mail);
        s.AddScoped<AuditLog>();
        s.AddScoped<AccountAudit>();
        s.AddScoped<EmailOutbox>();
        s.AddScoped<EmailOutboxProcessor>();
        s.AddScoped<UserAdministrationService>();
        s.AddScoped<UserAccountService>();

        services = s.BuildServiceProvider();
        usersScope = services.CreateScope();

        using (var db = Factory.CreateDbContext())
        {
            db.Database.EnsureCreated();
            db.Roles.AddRange(Roles.All.Select(r => new IdentityRole(r) { NormalizedName = r.ToUpperInvariant() }));
            db.SaveChanges();
        }

        // UserAdministrationService re-reads the signed-in admin's account, so the actors must exist.
        AddAccount(TestAudit.Ga.UserId!, TestAudit.Ga.UserName!, Roles.GraduateAssistant);
        AddAccount(Head.UserId!, Head.UserName!, Roles.DepartmentHead);
    }

    // Sign in as this one with CurrentUser.Actor = IdentityTestHost.Head.
    public static readonly AuditActor Head = new("user-head", "head@example.com", Roles.DepartmentHead);

    private void AddAccount(string id, string email, string role)
    {
        var user = new ApplicationUser { Id = id, UserName = email, Email = email, EmailConfirmed = true, DisplayName = email };
        Assert.True(Users.CreateAsync(user).GetAwaiter().GetResult().Succeeded);
        Assert.True(Users.AddToRoleAsync(user, role).GetAwaiter().GetResult().Succeeded);
    }

    // Each call resolves from a new scope, as each request or worker pass does in the app, so no
    // tracked entities are shared between the services under test.
    public T Get<T>() where T : notnull
    {
        var fresh = services.CreateScope();
        scopes.Add(fresh);
        return fresh.ServiceProvider.GetRequiredService<T>();
    }

    public DbContextOptions<ApplicationDbContext> DbOptions => services.GetRequiredService<DbContextOptions<ApplicationDbContext>>();

    public IDbContextFactory<ApplicationDbContext> Factory => services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();

    public UserManager<ApplicationUser> Users => usersScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

    public async Task<ApplicationUser> AddUserAsync(string email, string name = "Pat Observer", string role = Roles.ProgramAssistant)
    {
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, DisplayName = name };
        Assert.True((await Users.CreateAsync(user)).Succeeded);
        Assert.True((await Users.AddToRoleAsync(user, role)).Succeeded);
        return user;
    }

    public List<OutboxEmail> Outbox()
    {
        using var db = Factory.CreateDbContext();
        return db.OutboxEmails.AsNoTracking().OrderBy(e => e.OutboxEmailId).ToList();
    }

    public List<AuditEntry> AuditEntries() => TestAudit.Entries(Factory);

    public void Dispose()
    {
        foreach (var s in scopes)
        {
            s.Dispose();
        }
        usersScope.Dispose();
        services.Dispose();
        connection.Dispose();
    }
}

// Test-only: throws from CreateAsync for the emails in the host's FailCreateFor set, as a database
// failure would.
internal sealed class FailingUserManager(
    IUserStore<ApplicationUser> store,
    IOptions<IdentityOptions> options,
    IPasswordHasher<ApplicationUser> hasher,
    IEnumerable<IUserValidator<ApplicationUser>> userValidators,
    IEnumerable<IPasswordValidator<ApplicationUser>> passwordValidators,
    ILookupNormalizer normalizer,
    IdentityErrorDescriber errors,
    IServiceProvider serviceProvider,
    ILogger<UserManager<ApplicationUser>> logger,
    HashSet<string> failFor)
    : UserManager<ApplicationUser>(store, options, hasher, userValidators, passwordValidators, normalizer, errors,
        serviceProvider, logger)
{
    public override Task<IdentityResult> CreateAsync(ApplicationUser user) =>
        failFor.Contains(user.Email ?? "")
            ? throw new InvalidOperationException("simulated database failure for " + user.Email)
            : base.CreateAsync(user);
}
