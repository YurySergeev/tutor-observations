using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using TutorObservations.Web.Data.Accounts;
using Microsoft.EntityFrameworkCore;
using TutorObservations.Web.Components;
using TutorObservations.Web.Components.Account;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Import;
using TutorObservations.Web.Data.Mail;
using TutorObservations.Web.Data.Reports;

// "dotnet run -- import <workbook.xlsx> ..." loads the ASC Excel workbook instead of starting the web server.
var importArgs = args.Length > 0 && args[0] == ImportCommand.Name ? args[1..] : null;

var builder = WebApplication.CreateBuilder(importArgs is null ? args : []);
if (importArgs is not null)
{
    builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
}

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<IdentityRedirectManager>();
builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();

builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = IdentityConstants.ApplicationScheme;
        options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
    })
    .AddIdentityCookies();

builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = true;

    // Every completed sign-in (password, passkey, two-factor or recovery code) goes to the audit log
    // here, once. Pages that only re-issue the cookie after a change are not sign-ins.
    options.Events.OnSignedIn = context =>
        context.Principal is null || TutorObservations.Web.Data.Audit.AccountAudit.IsCookieRefresh(context.Request.Path)
            ? Task.CompletedTask
            : context.HttpContext.RequestServices
                .GetRequiredService<TutorObservations.Web.Data.Audit.AccountAudit>()
                .SignedInAsync(context.Principal);
});

// Re-check the account behind a sign-in cookie at most a minute after it was last checked
// (the default is 30 minutes). A cookie for a deleted account, or one from another local
// database, is then rejected on the next page load instead of reaching pages that need the account.
builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(1));

// Database. Locally the connection string is a user-secret (see "Run it locally" in the README);
// when hosted it comes from the ConnectionStrings__DefaultConnection environment variable.
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException(
        "Connection string 'DefaultConnection' not found. Locally, set it with: dotnet user-secrets set " +
        "\"ConnectionStrings:DefaultConnection\" \"<connection string>\" --project src/TutorObservations.Web (see the README).");

// Blazor Server: pages inject IDbContextFactory<ApplicationDbContext> and create a short-lived
// context per operation (await using var db = await DbFactory.CreateDbContextAsync();).
// A scoped ApplicationDbContext is also registered for ASP.NET Core Identity.
builder.Services.AddDbContextFactory<ApplicationDbContext>(options =>
    options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure()));
builder.Services.AddDatabaseDeveloperPageExceptionFilter();

builder.Services.AddIdentityCore<ApplicationUser>(options =>
    {
        options.SignIn.RequireConfirmedAccount = true;
        options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
        options.User.RequireUniqueEmail = true;
        options.Password.RequiredLength = PasswordRules.MinimumLength; // upper, lower, digit and symbol: Identity's defaults
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders();

// At most SignIn:MaxPostsPerMinute posts of the sign-in and password-reset forms from one address.
builder.Services.AddSignInRateLimit(builder.Configuration);

// One-time password links stay valid this many days, whether emailed or copied from the Users page;
// 3 days covers a weekend.
builder.Services.Configure<DataProtectionTokenProviderOptions>(o =>
    o.TokenLifespan = TimeSpan.FromDays(builder.Configuration.GetValue("Identity:PasswordLinkDays", 3)));

// Identity's own pages (forgot password, change email, resend confirmation) stay without email: only invitations and
// password links are sent, through the outbox (Data/Mail).
builder.Services.AddSingleton<IEmailSender<ApplicationUser>, IdentityNoOpEmailSender>();

// Invitation and password-link emails. Off unless Email:Provider is set (see the README).
var emailProblems = builder.AddEmail();
builder.Services.AddScoped<UserAccountService>();

// Liveness only. Deliberately no database check: probes would keep the free Azure SQL
// database awake and use up its free allowance.
builder.Services.AddHealthChecks();

// Tracking roster, observations and forms (pages call this instead of the DbContext).
// In the container, local time is UTC unless TZ is set. Azure sets TZ=America/New_York.
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<TutorObservations.Web.Data.SemesterService>();
builder.Services.AddScoped<TutorObservations.Web.Data.Tracking.TrackingService>();
builder.Services.AddScoped<TutorObservations.Web.Data.AppointmentImporter>();
builder.Services.AddScoped<TutorObservations.Web.Data.Import.RosterCsvImporter>();
builder.Services.AddScoped<TutorObservations.Web.Data.Scheduling.SchedulingService>();
builder.Services.AddScoped<TutorObservations.Web.Data.Scheduling.AvailabilityService>();
builder.Services.AddScoped<TutorObservations.Web.Data.Reports.ReportService>();
builder.Services.AddScoped<TutorObservations.Web.Data.Statistics.StatisticsService>();
builder.Services.AddScoped<TutorObservations.Web.Data.Analytics.AnalyticsService>();
builder.Services.AddScoped<Radzen.TooltipService>();
builder.Services.AddScoped<TutorObservations.Web.Data.Home.MyDayService>();
builder.Services.AddScoped<TutorObservations.Web.Data.Tracking.TutorSearchService>();

// Audit log: who did what. The current user comes from the circuit on interactive pages and from
// the request on static pages and endpoints, so both need to be available.
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<TutorObservations.Web.Data.Audit.ICurrentUser, TutorObservations.Web.Data.Audit.CurrentUser>();
builder.Services.AddScoped<TutorObservations.Web.Data.Audit.AuditLog>();
builder.Services.AddScoped<TutorObservations.Web.Data.Audit.AccountAudit>();
builder.Services.AddScoped<TutorObservations.Web.Data.Administration.UserAdministrationService>();

if (!builder.Environment.IsDevelopment())
{
    // Keep cookie-encryption keys in the database so logins survive container restarts.
    builder.Services.AddDataProtection()
        .SetApplicationName("TutorObservations")
        .PersistKeysToDbContext<ApplicationDbContext>();

    // Browsers remember to use HTTPS only for a year (the template default is 30 days). Not for
    // subdomains: the site lives on a shared Azure domain.
    builder.Services.AddHsts(options => options.MaxAge = TimeSpan.FromDays(365));

    // The host (Azure Container Apps) terminates HTTPS and forwards plain HTTP to the app.
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
    });
}

var app = builder.Build();

if (emailProblems.Count == 0 && !app.Services.GetRequiredService<EmailFeature>().On)
{
    app.Logger.LogInformation("Email is off (Email:Provider is not set)");
}
foreach (var problem in emailProblems)
{
    app.Logger.LogError("Email is off: {Problem}", problem);
}

if (app.Configuration.GetValue("Database:InitializeOnStartup", false))
{
    await DbInitializer.InitializeAsync(app.Services);
}

if (importArgs is not null)
{
    Environment.ExitCode = await ImportCommand.RunAsync(app.Services, importArgs);
    return;
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
}
else
{
    app.UseForwardedHeaders();
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts(); // a year (AddHsts above)
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

// No framing by other sites, nosniff, Referrer-Policy and a Content-Security-Policy.
app.UseMiddleware<SecurityHeadersMiddleware>(app.Environment.IsDevelopment());

// After UseForwardedHeaders, so the limit is per browser address and not per Azure's proxy.
app.UseRateLimiter();

// Explicit so that re-executed status-code pages (/not-found) also go through authorization.
app.UseAuthentication();
app.UseAuthorization();

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    // Blazor sends its own "frame-ancestors 'self'" policy; match SecurityHeadersMiddleware's 'none'.
    .AddInteractiveServerRenderMode(options => options.ContentSecurityFrameAncestorsPolicy = "'none'");

// Add additional endpoints required by the Identity /Account Razor components.
app.MapAdditionalIdentityEndpoints();
app.MapReportEndpoints();
app.MapHealthChecks("/healthz").AllowAnonymous();

app.Run();

// Lets the test project reference the app's entry point.
public partial class Program { }
