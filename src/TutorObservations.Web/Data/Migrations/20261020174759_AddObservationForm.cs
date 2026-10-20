using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TutorObservations.Web.Migrations
{
    /// <inheritdoc />
    public partial class AddObservationForm : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ObservationForms",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TutorId = table.Column<int>(type: "int", nullable: false),
                    ObserverId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ObserverName = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ObservationNumber = table.Column<int>(type: "int", nullable: false),
                    ObservedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Subject = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Location = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    StudentCount = table.Column<int>(type: "int", nullable: true),
                    NametagWorn = table.Column<bool>(type: "bit", nullable: false),
                    Summary = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    PostMeetingDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DidWell = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CouldImprove = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Goal = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ActionStep1 = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ActionStep2 = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ObservationForms", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EvalScores",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ObservationFormId = table.Column<int>(type: "int", nullable: false),
                    Category = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Rating = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EvalScores", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EvalScores_ObservationForms_ObservationFormId",
                        column: x => x.ObservationFormId,
                        principalTable: "ObservationForms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EvalScores_ObservationFormId",
                table: "EvalScores",
                column: "ObservationFormId");

            migrationBuilder.CreateIndex(
                name: "IX_ObservationForms_TutorId_ObservationNumber",
                table: "ObservationForms",
                columns: new[] { "TutorId", "ObservationNumber" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EvalScores");

            migrationBuilder.DropTable(
                name: "ObservationForms");
        }
    }
}
