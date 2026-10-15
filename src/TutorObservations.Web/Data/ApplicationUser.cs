using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace TutorObservations.Web.Data;

// Staff account (Program Assistant, Graduate Assistant or Department Head).
// Accounts are created by an admin on the Users page; there is no public sign-up.
public class ApplicationUser : IdentityUser
{
    [MaxLength(100)]
    public string DisplayName { get; set; } = "";
}
