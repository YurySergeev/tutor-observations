using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TutorObservations.Web.Migrations
{
    /// <inheritdoc />
    public partial class OneWaitingEmailPerUser : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // A database that already has two waiting emails for one person (from a double click)
            // would refuse the unique index: keep each person's oldest and mark the rest failed.
            migrationBuilder.Sql(@"
UPDATE OutboxEmails
SET Status = N'Failed', LastError = N'Duplicate of an earlier waiting email'
WHERE Status = N'Pending'
  AND OutboxEmailId > (SELECT MIN(p.OutboxEmailId) FROM OutboxEmails p
                       WHERE p.UserId = OutboxEmails.UserId AND p.Status = N'Pending');");

            migrationBuilder.DropIndex(
                name: "IX_OutboxEmails_UserId",
                table: "OutboxEmails");

            migrationBuilder.CreateIndex(
                name: "IX_OutboxEmails_UserId_OnePending",
                table: "OutboxEmails",
                column: "UserId",
                unique: true,
                filter: "[Status] = 'Pending'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OutboxEmails_UserId_OnePending",
                table: "OutboxEmails");

            migrationBuilder.CreateIndex(
                name: "IX_OutboxEmails_UserId",
                table: "OutboxEmails",
                column: "UserId");
        }
    }
}
