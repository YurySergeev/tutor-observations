namespace TutorObservations.Web.Components.Account;

// The password rule Identity enforces (Program.cs), and the words the password pages show for it, so
// a new user is told the real rule before they pick a password rather than after.
public static class PasswordRules
{
    public const int MinimumLength = 10;

    public const string Hint = "At least 10 characters, with an upper-case letter, a lower-case letter, a number and a symbol.";
}
