namespace TutorObservations.Web.Data;

public static class Roles
{
    public const string ProgramAssistant = "PA";
    public const string GraduateAssistant = "GA";
    public const string DepartmentHead = "DeptHead";

    // Use in [Authorize(Roles = Roles.Admins)] and <AuthorizeView Roles="@Roles.Admins">.
    public const string Admins = GraduateAssistant + "," + DepartmentHead;
    public const string Staff = ProgramAssistant + "," + Admins;

    public static readonly string[] All = [ProgramAssistant, GraduateAssistant, DepartmentHead];

    public static string DisplayName(string role) => role switch
    {
        ProgramAssistant => "Program Assistant",
        GraduateAssistant => "Graduate Assistant",
        DepartmentHead => "Department Head",
        _ => role,
    };
}
