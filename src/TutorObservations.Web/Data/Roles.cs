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

    // Accepts the code or the name as people write it: "PA", "Program Assistant", "Dept. Head" ...
    public static bool TryParse(string? text, out string role)
    {
        var key = new string((text ?? "").Where(char.IsLetter).ToArray()).ToUpperInvariant();
        role = key switch
        {
            "PA" or "PROGRAMASSISTANT" or "PROGRAMASST" => ProgramAssistant,
            "GA" or "GRADUATEASSISTANT" or "GRADASSISTANT" or "GRADUATEASST" or "GRADASST" => GraduateAssistant,
            "DEPTHEAD" or "DEPARTMENTHEAD" => DepartmentHead,
            _ => "",
        };
        return role.Length > 0;
    }
}
