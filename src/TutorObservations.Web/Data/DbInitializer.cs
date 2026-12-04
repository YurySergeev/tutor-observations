using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace TutorObservations.Web.Data;

// Startup setup when Database:InitializeOnStartup is true:
//  1. migrations, then any missing default locations
//  2. roles
//  3. Development only: one account per role from DevAccounts, password reset every start
//  4. the first admin from config if there is none (hosted sites)
//  5. demo site only: same as 3 from Demo:TestAccounts
public static class DbInitializer
{
    public static async Task InitializeAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var config = sp.GetRequiredService<IConfiguration>();
        var env = sp.GetRequiredService<IHostEnvironment>();
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DbInitializer));

        await using (var db = await sp.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContextAsync())
        {
            try
            {
                await db.Database.MigrateAsync();
            }
            catch (SqlException ex)
            {
                logger.LogCritical(ex,
                    "Could not connect to the database. Running locally? Start Docker Desktop, run 'docker compose up -d' " +
                    "in the repo folder, and wait until 'docker ps' shows tutorobs-sql as (healthy). Then run the app again.");
                throw;
            }

            // Not part of the migration: if this fails the site still starts, with the locations it has.
            try
            {
                var added = await DefaultLocations.AddMissingAsync(db);
                if (added.Count > 0)
                {
                    logger.LogInformation("Added default locations: {Locations}.", string.Join(", ", added));
                }
            }
            catch (Exception ex) when (ex is DbUpdateException or SqlException)
            {
                logger.LogWarning(ex, "Could not add the default locations.");
            }
        }

        var roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in Roles.All)
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                await roleManager.CreateAsync(new IdentityRole(role));
            }
        }

        var userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();

        // Development only, and only when DevAccounts exists. Runs first so the dev GA is the admin.
        // The password is reset every start so everyone signs in the same way after testing.
        if (env.IsDevelopment())
        {
            await SeedAccountsAsync(userManager, config, logger, "DevAccounts", keepPassword: true);
        }

        await EnsureBootstrapAdminAsync(userManager, config, logger);

        // Hosted demo: one account per role, one shared password, reset every start so a tester can't
        // lock the others out. Off unless Demo:TestAccounts:Password is set; never with real data.
        if (!string.IsNullOrWhiteSpace(config["Demo:TestAccounts:Password"]))
        {
            logger.LogWarning("Demo test accounts are ON: shared-password accounts exist for every role.");
            await SeedAccountsAsync(userManager, config, logger, "Demo:TestAccounts", keepPassword: true);
        }
    }

    private static async Task EnsureBootstrapAdminAsync(
        UserManager<ApplicationUser> userManager, IConfiguration config, ILogger logger)
    {
        var hasAdmin = (await userManager.GetUsersInRoleAsync(Roles.GraduateAssistant)).Count > 0
                    || (await userManager.GetUsersInRoleAsync(Roles.DepartmentHead)).Count > 0;
        if (hasAdmin)
        {
            return;
        }

        var email = config["Bootstrap:AdminEmail"];
        var password = config["Bootstrap:AdminPassword"];
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            logger.LogWarning("No admin account exists. Set Bootstrap:AdminEmail and Bootstrap:AdminPassword to create one.");
            return;
        }

        var admin = await userManager.FindByEmailAsync(email);
        if (admin is null)
        {
            admin = new ApplicationUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                DisplayName = config["Bootstrap:AdminName"] ?? "Administrator",
            };
            var created = await userManager.CreateAsync(admin, password);
            if (!created.Succeeded)
            {
                logger.LogError("Could not create the bootstrap admin: {Errors}",
                    string.Join("; ", created.Errors.Select(e => e.Description)));
                return;
            }
        }

        await userManager.AddToRoleAsync(admin, Roles.GraduateAssistant);
        logger.LogInformation("Created bootstrap admin {Email}.", email);
    }

    // One account per role so every developer has the same logins without clicking
    // through the Users page. Configured in appsettings.Development.json.
    private sealed class DevAccount
    {
        public string Email { get; init; } = "";
        public string Name { get; init; } = "";
        public string Role { get; init; } = "";
    }

    // section: "DevAccounts" or "Demo:TestAccounts"; each has Users and a Password.
    // keepPassword: also set an existing account back to the configured password and unlock it.
    private static async Task SeedAccountsAsync(
        UserManager<ApplicationUser> userManager, IConfiguration config, ILogger logger, string section, bool keepPassword)
    {
        var password = config[$"{section}:Password"];
        var accounts = config.GetSection($"{section}:Users").Get<DevAccount[]>();
        if (accounts is null || accounts.Length == 0)
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(password))
        {
            // The password is a user-secret, so it never sits in the repo.
            logger.LogInformation(
                "Dev accounts not created: set {Section}:Password with dotnet user-secrets (see the README).", section);
            return;
        }

        foreach (var account in accounts)
        {
            if (string.IsNullOrWhiteSpace(account.Email) || !Roles.All.Contains(account.Role))
            {
                logger.LogWarning(
                    "Skipped dev account {Email}: the email is blank or {Role} is not a known role.",
                    account.Email, account.Role);
                continue;
            }

            var user = await userManager.FindByEmailAsync(account.Email);
            if (user is null)
            {
                user = new ApplicationUser
                {
                    UserName = account.Email,
                    Email = account.Email,
                    EmailConfirmed = true,
                    DisplayName = string.IsNullOrWhiteSpace(account.Name) ? account.Email : account.Name,
                };

                var created = await userManager.CreateAsync(user, password);
                if (!created.Succeeded)
                {
                    logger.LogError("Could not create dev account {Email}: {Errors}",
                        account.Email, string.Join("; ", created.Errors.Select(e => e.Description)));
                    continue;
                }

                logger.LogInformation("Created dev account {Email} as {Role}.", account.Email, account.Role);
            }
            else if (keepPassword && !await userManager.CheckPasswordAsync(user, password))
            {
                var token = await userManager.GeneratePasswordResetTokenAsync(user);
                var reset = await userManager.ResetPasswordAsync(user, token, password);
                if (!reset.Succeeded)
                {
                    logger.LogError("Could not reset the password of {Email}: {Errors}",
                        account.Email, string.Join("; ", reset.Errors.Select(e => e.Description)));
                }
            }

            if (keepPassword)
            {
                await userManager.SetLockoutEndDateAsync(user, null);
                await userManager.ResetAccessFailedCountAsync(user);
            }

            if (!await userManager.IsInRoleAsync(user, account.Role))
            {
                await userManager.AddToRoleAsync(user, account.Role);
            }
        }
    }
}
