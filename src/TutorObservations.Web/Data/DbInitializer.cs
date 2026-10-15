using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace TutorObservations.Web.Data;

// Runs at startup when Database:InitializeOnStartup is true:
//  1. applies EF Core migrations,
//  2. creates the roles,
//  3. creates the first admin account from configuration if no admin exists yet.
public static class DbInitializer
{
    public static async Task InitializeAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var config = sp.GetRequiredService<IConfiguration>();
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
}
