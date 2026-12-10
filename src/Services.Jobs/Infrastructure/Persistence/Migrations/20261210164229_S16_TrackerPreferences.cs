using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace YourInterview.Services.Jobs.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S16_TrackerPreferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ghosting_dismissals",
                schema: "jobs",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    DismissedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ghosting_dismissals", x => new { x.UserId, x.ApplicationId });
                    table.ForeignKey(
                        name: "FK_ghosting_dismissals_applications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalSchema: "jobs",
                        principalTable: "applications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "tracker_preferences",
                schema: "jobs",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    StaleDays = table.Column<int>(type: "integer", nullable: false),
                    WeeklyGoal = table.Column<int>(type: "integer", nullable: false),
                    WeeklyGoalSet = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tracker_preferences", x => x.UserId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ghosting_dismissals_ApplicationId",
                schema: "jobs",
                table: "ghosting_dismissals",
                column: "ApplicationId");

            migrationBuilder.CreateIndex(
                name: "IX_ghosting_dismissals_UserId",
                schema: "jobs",
                table: "ghosting_dismissals",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ghosting_dismissals",
                schema: "jobs");

            migrationBuilder.DropTable(
                name: "tracker_preferences",
                schema: "jobs");
        }
    }
}
