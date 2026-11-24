using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace TutorObservations.Web.Data;

// Runs at startup when Database:InitializeOnStartup is true:
//  1. applies EF Core migrations, then adds the default locations that are missing (DefaultLocations),
//  2. creates the roles,
//  3. in Development only, creates one sign-in-ready account per role from DevAccounts, all with the
//     DevAccounts:Password user-secret, and puts that password back at every start,
//  4. creates the first admin account from configuration if no admin exists yet (hosted sites;
//     locally the dev GA account already is one),
//  5. on a demo site only, does the same as 3 from Demo:TestAccounts when its password is set.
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

        // Local convenience only. Never runs outside Development, and never when the
        // DevAccounts section is absent, which is the case for every non-dev settings file.
        // Runs first, so the dev GA account counts as the admin and no separate one is needed.
        // The password is put back at every start: every developer signs in the same way, whatever
        // was changed or locked out while testing.
        if (env.IsDevelopment())
        {
            await SeedAccountsAsync(userManager, config, logger, "DevAccounts", keepPassword: true);
        }

        await EnsureBootstrapAdminAsync(userManager, config, logger);

        // The hosted demo: one account per role sharing one password, so the team and the stakeholder
        // can see what each role sees. Off unless Demo:TestAccounts:Password is set, which must never
        // be done on a site holding real records. The password is put back at every start, so one
        // tester changing it cannot lock the others out.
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
