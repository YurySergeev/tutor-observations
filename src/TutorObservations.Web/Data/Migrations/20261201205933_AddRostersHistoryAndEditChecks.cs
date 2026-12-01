using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TutorObservations.Web.Migrations
{
    /// <inheritdoc />
    public partial class AddRostersHistoryAndEditChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ProgramAssistants_ApplicationUserId",
                table: "ProgramAssistants");

            migrationBuilder.AddColumn<Guid>(
                name: "Version",
                table: "Tutors",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "Version",
                table: "ObservationForms",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateTable(
                name: "ObservationFormRevisions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ObservationFormId = table.Column<int>(type: "int", nullable: false),
                    ReplacedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReplacedByUserId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ReplacedByName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    Snapshot = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ObservationFormRevisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ObservationFormRevisions_ObservationForms_ObservationFormId",
                        column: x => x.ObservationFormId,
                        principalTable: "ObservationForms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SemesterTutors",
                columns: table => new
                {
                    SemesterId = table.Column<int>(type: "int", nullable: false),
                    TutorId = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SemesterTutors", x => new { x.SemesterId, x.TutorId });
                    table.ForeignKey(
                        name: "FK_SemesterTutors_Semesters_SemesterId",
                        column: x => x.SemesterId,
                        principalTable: "Semesters",
                        principalColumn: "SemesterId",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SemesterTutors_Tutors_TutorId",
                        column: x => x.TutorId,
                        principalTable: "Tutors",
                        principalColumn: "TutorId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProgramAssistants_ApplicationUserId",
                table: "ProgramAssistants",
                column: "ApplicationUserId",
                unique: true,
                filter: "[ApplicationUserId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ObservationFormRevisions_ObservationFormId",
                table: "ObservationFormRevisions",
                column: "ObservationFormId");

            migrationBuilder.CreateIndex(
                name: "IX_SemesterTutors_TutorId",
                table: "SemesterTutors",
                column: "TutorId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ObservationFormRevisions");

            migrationBuilder.DropTable(
                name: "SemesterTutors");

            migrationBuilder.DropIndex(
                name: "IX_ProgramAssistants_ApplicationUserId",
                table: "ProgramAssistants");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "Tutors");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "ObservationForms");

            migrationBuilder.CreateIndex(
                name: "IX_ProgramAssistants_ApplicationUserId",
                table: "ProgramAssistants",
                column: "ApplicationUserId");
        }
    }
}
