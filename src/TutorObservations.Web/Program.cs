using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using TutorObservations.Web.Components;
using TutorObservations.Web.Components.Account;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Import;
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
});

// Database. The connection string comes from appsettings.Development.json locally
// and from the ConnectionStrings__DefaultConnection environment variable when hosted.
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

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
        options.Password.RequiredLength = 10;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders();

builder.Services.AddSingleton<IEmailSender<ApplicationUser>, IdentityNoOpEmailSender>();

// Tracking roster, observations and forms (pages call this instead of the DbContext).
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<TutorObservations.Web.Data.Tracking.TrackingService>();
builder.Services.AddScoped<TutorObservations.Web.Data.AppointmentImporter>();
builder.Services.AddScoped<TutorObservations.Web.Data.Scheduling.SchedulingService>();
builder.Services.AddScoped<TutorObservations.Web.Data.Scheduling.AvailabilityService>();
builder.Services.AddScoped<TutorObservations.Web.Data.Reports.ReportService>();

if (!builder.Environment.IsDevelopment())
{
    // Keep cookie-encryption keys in the database so logins survive container restarts.
    builder.Services.AddDataProtection()
        .SetApplicationName("TutorObservations")
        .PersistKeysToDbContext<ApplicationDbContext>();

    // The host (Azure Container Apps) terminates HTTPS and forwards plain HTTP to the app.
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
    });
}

var app = builder.Build();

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
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

// Explicit so that re-executed status-code pages (/not-found) also go through authorization.
app.UseAuthentication();
app.UseAuthorization();

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// Add additional endpoints required by the Identity /Account Razor components.
app.MapAdditionalIdentityEndpoints();
app.MapReportEndpoints();

app.Run();

// Lets the test project reference the app's entry point.
public partial class Program { }
