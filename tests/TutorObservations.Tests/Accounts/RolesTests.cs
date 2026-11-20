using TutorObservations.Web.Data;

namespace TutorObservations.Tests.Accounts;

public class RolesTests
{
    [Theory]
    [InlineData("PA", Roles.ProgramAssistant)]
    [InlineData("program assistant", Roles.ProgramAssistant)]
    [InlineData("ga", Roles.GraduateAssistant)]
    [InlineData("Graduate Assistant", Roles.GraduateAssistant)]
    [InlineData("Grad Assistant", Roles.GraduateAssistant)]
    [InlineData("DeptHead", Roles.DepartmentHead)]
    [InlineData("Dept. Head", Roles.DepartmentHead)]
    [InlineData("department head", Roles.DepartmentHead)]
    [InlineData("Program Asst", Roles.ProgramAssistant)]
    [InlineData("Grad Asst", Roles.GraduateAssistant)]
    [InlineData("Graduate Asst.", Roles.GraduateAssistant)]
    public void Roles_are_read_the_way_people_write_them(string text, string role)
    {
        Assert.True(Roles.TryParse(text, out var parsed));
        Assert.Equal(role, parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Admin")]
    [InlineData(null)]
    public void Anything_else_is_not_a_role(string? text)
    {
        Assert.False(Roles.TryParse(text, out var parsed));
        Assert.Equal("", parsed);
    }
}
