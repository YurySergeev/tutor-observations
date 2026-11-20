using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TutorObservations.Web.Migrations
{
    /// <inheritdoc />
    public partial class MergeClaimIntoObservation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ObservationClaims");

            migrationBuilder.DropColumn(
                name: "ObserverId",
                table: "ObserverAvailabilities");

            migrationBuilder.AddColumn<int>(
                name: "ProgramAssistantId",
                table: "ObserverAvailabilities",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TutoringSessionId",
                table: "Observations",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ObserverAvailabilities_ProgramAssistantId_Day",
                table: "ObserverAvailabilities",
                columns: new[] { "ProgramAssistantId", "Day" });

            migrationBuilder.CreateIndex(
                name: "IX_Observations_TutorId",
                table: "Observations",
                column: "TutorId",
                unique: true,
                filter: "[Status] = 'Scheduled' AND [TutoringSessionId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Observations_TutoringSessionId",
                table: "Observations",
                column: "TutoringSessionId",
                unique: true,
                filter: "[Status] = 'Scheduled' AND [TutoringSessionId] IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_Observations_TutoringSessions_TutoringSessionId",
                table: "Observations",
                column: "TutoringSessionId",
                principalTable: "TutoringSessions",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_ObserverAvailabilities_ProgramAssistants_ProgramAssistantId",
                table: "ObserverAvailabilities",
                column: "ProgramAssistantId",
                principalTable: "ProgramAssistants",
                principalColumn: "ProgramAssistantId",
                onDelete: ReferentialAction.Cascade);

            // One spelling for the cancelled status. SessionStatus.Cancelled became Canceled.
            migrationBuilder.Sql("UPDATE TutoringSessions SET Status = 'Canceled' WHERE Status = 'Cancelled';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Observations_TutoringSessions_TutoringSessionId",
                table: "Observations");

            migrationBuilder.DropForeignKey(
                name: "FK_ObserverAvailabilities_ProgramAssistants_ProgramAssistantId",
                table: "ObserverAvailabilities");

            migrationBuilder.DropIndex(
                name: "IX_ObserverAvailabilities_ProgramAssistantId_Day",
                table: "ObserverAvailabilities");

            migrationBuilder.DropIndex(
                name: "IX_Observations_TutorId",
                table: "Observations");

            migrationBuilder.DropIndex(
                name: "IX_Observations_TutoringSessionId",
                table: "Observations");

            migrationBuilder.DropColumn(
                name: "ProgramAssistantId",
                table: "ObserverAvailabilities");

            migrationBuilder.DropColumn(
                name: "TutoringSessionId",
                table: "Observations");

            migrationBuilder.AddColumn<string>(
                name: "ObserverId",
                table: "ObserverAvailabilities",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "ObservationClaims",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CancelReason = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ObservationFormId = table.Column<int>(type: "int", nullable: true),
                    ObservationNumber = table.Column<int>(type: "int", nullable: false),
                    ObserverId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ObserverName = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    TutorId = table.Column<int>(type: "int", nullable: false),
                    TutoringSessionId = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ObservationClaims", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ObservationClaims_TutorId_ObservationNumber",
                table: "ObservationClaims",
                columns: new[] { "TutorId", "ObservationNumber" },
                unique: true,
                filter: "[Status] = 'Scheduled'");

            migrationBuilder.CreateIndex(
                name: "IX_ObservationClaims_TutoringSessionId",
                table: "ObservationClaims",
                column: "TutoringSessionId",
                unique: true,
                filter: "[Status] = 'Scheduled'");
        }
    }
}
