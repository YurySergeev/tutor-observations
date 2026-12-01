using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using TutorObservations.Web.Data;

namespace TutorObservations.Tests.Accounts;

// Every app page needs a role, not just a sign-in: an account whose role was removed must not see
// tutor names, progress or forms.
public class PageAuthorizationTests
{
    // Pages anyone signed in may open. Home says "No role" for an account without one.
    private static readonly string[] SignInOnly = ["Home", "Error", "NotFound"];

    private static IEnumerable<Type> AppPages() =>
        typeof(Roles).Assembly.GetTypes()
            .Where(t => t.Namespace?.StartsWith("TutorObservations.Web.Components.Pages", StringComparison.Ordinal) == true)
            .Where(t => t.GetCustomAttributes<RouteAttribute>().Any());

    [Fact]
    public void Every_app_page_requires_a_staff_or_admin_role()
    {
        var open = AppPages()
            .Where(t => !SignInOnly.Contains(t.Name))
            .Where(t => !t.GetCustomAttributes<AuthorizeAttribute>(inherit: true).Any(a => !string.IsNullOrEmpty(a.Roles)))
            .Select(t => t.Name)
            .ToList();

        Assert.Empty(open);
    }

    [Fact]
    public void Statistics_is_for_staff()
    {
        var statistics = AppPages().Single(t => t.Name == "Statistics");

        Assert.Contains(statistics.GetCustomAttributes<AuthorizeAttribute>(inherit: true), a => a.Roles == Roles.Staff);
    }
}
