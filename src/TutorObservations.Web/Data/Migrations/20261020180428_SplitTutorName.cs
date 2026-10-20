using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TutorObservations.Web.Migrations
{
    /// <inheritdoc />
    public partial class SplitTutorName : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "TutorName",
                table: "TutorObservations",
                newName: "LastName");

            migrationBuilder.AddColumn<string>(
                name: "FirstName",
                table: "TutorObservations",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FirstName",
                table: "TutorObservations");

            migrationBuilder.RenameColumn(
                name: "LastName",
                table: "TutorObservations",
                newName: "TutorName");
        }
    }
}
