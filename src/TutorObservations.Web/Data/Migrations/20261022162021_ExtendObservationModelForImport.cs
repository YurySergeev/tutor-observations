using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TutorObservations.Web.Migrations
{
    /// <inheritdoc />
    public partial class ExtendObservationModelForImport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Observations_TutorId",
                table: "Observations");

            migrationBuilder.AlterColumn<string>(
                name: "User",
                table: "Tutors",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AlterColumn<string>(
                name: "TutorName",
                table: "Tutors",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AlterColumn<string>(
                name: "Status",
                table: "Tutors",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)",
                oldNullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Notes",
                table: "Tutors",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "Name",
                table: "Semesters",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AlterColumn<int>(
                name: "ObservationNumber",
                table: "Observations",
                type: "int",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int");

            migrationBuilder.AddColumn<string>(
                name: "AppointmentType",
                table: "Observations",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MeetingType",
                table: "Observations",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProgramAssistantId",
                table: "Observations",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "Observations",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Scheduled"); // existing rows start as Scheduled

            migrationBuilder.AlterColumn<string>(
                name: "Name",
                table: "Locations",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.CreateTable(
                name: "ProgramAssistants",
                columns: table => new
                {
                    ProgramAssistantId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    FirstName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    LastName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Initials = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    ApplicationUserId = table.Column<string>(type: "nvarchar(450)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProgramAssistants", x => x.ProgramAssistantId);
                    table.ForeignKey(
                        name: "FK_ProgramAssistants_AspNetUsers_ApplicationUserId",
                        column: x => x.ApplicationUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Tutors_User",
                table: "Tutors",
                column: "User",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Semesters_Name",
                table: "Semesters",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Observations_ProgramAssistantId",
                table: "Observations",
                column: "ProgramAssistantId");

            migrationBuilder.CreateIndex(
                name: "IX_Observations_ScheduledDate_LocationId",
                table: "Observations",
                columns: new[] { "ScheduledDate", "LocationId" });

            migrationBuilder.CreateIndex(
                name: "IX_Observations_TutorId_ScheduledDate",
                table: "Observations",
                columns: new[] { "TutorId", "ScheduledDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Observations_TutorId_SemesterId_ObservationNumber",
                table: "Observations",
                columns: new[] { "TutorId", "SemesterId", "ObservationNumber" },
                unique: true,
                filter: "[ObservationNumber] IS NOT NULL AND [SemesterId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Locations_Name",
                table: "Locations",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProgramAssistants_ApplicationUserId",
                table: "ProgramAssistants",
                column: "ApplicationUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ProgramAssistants_Initials",
                table: "ProgramAssistants",
                column: "Initials",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Observations_ProgramAssistants_ProgramAssistantId",
                table: "Observations",
                column: "ProgramAssistantId",
                principalTable: "ProgramAssistants",
                principalColumn: "ProgramAssistantId",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Observations_ProgramAssistants_ProgramAssistantId",
                table: "Observations");

            migrationBuilder.DropTable(
                name: "ProgramAssistants");

            migrationBuilder.DropIndex(
                name: "IX_Tutors_User",
                table: "Tutors");

            migrationBuilder.DropIndex(
                name: "IX_Semesters_Name",
                table: "Semesters");

            migrationBuilder.DropIndex(
                name: "IX_Observations_ProgramAssistantId",
                table: "Observations");

            migrationBuilder.DropIndex(
                name: "IX_Observations_ScheduledDate_LocationId",
                table: "Observations");

            migrationBuilder.DropIndex(
                name: "IX_Observations_TutorId_ScheduledDate",
                table: "Observations");

            migrationBuilder.DropIndex(
                name: "IX_Observations_TutorId_SemesterId_ObservationNumber",
                table: "Observations");

            migrationBuilder.DropIndex(
                name: "IX_Locations_Name",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "Notes",
                table: "Tutors");

            migrationBuilder.DropColumn(
                name: "AppointmentType",
                table: "Observations");

            migrationBuilder.DropColumn(
                name: "MeetingType",
                table: "Observations");

            migrationBuilder.DropColumn(
                name: "ProgramAssistantId",
                table: "Observations");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "Observations");

            migrationBuilder.AlterColumn<string>(
                name: "User",
                table: "Tutors",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(50)",
                oldMaxLength: 50);

            migrationBuilder.AlterColumn<string>(
                name: "TutorName",
                table: "Tutors",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(200)",
                oldMaxLength: 200);

            migrationBuilder.AlterColumn<string>(
                name: "Status",
                table: "Tutors",
                type: "nvarchar(max)",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(20)",
                oldMaxLength: 20,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "Name",
                table: "Semesters",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(50)",
                oldMaxLength: 50);

            migrationBuilder.AlterColumn<int>(
                name: "ObservationNumber",
                table: "Observations",
                type: "int",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "Name",
                table: "Locations",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(100)",
                oldMaxLength: 100);

            migrationBuilder.CreateIndex(
                name: "IX_Observations_TutorId",
                table: "Observations",
                column: "TutorId");
        }
    }
}
