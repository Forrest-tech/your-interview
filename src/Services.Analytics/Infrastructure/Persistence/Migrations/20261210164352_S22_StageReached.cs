using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace YourInterview.Services.Analytics.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S22_StageReached : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "application_stage_reached",
                schema: "analytics",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Stage = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    FirstReachedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_application_stage_reached", x => new { x.UserId, x.ApplicationId, x.Stage });
                });

            migrationBuilder.CreateIndex(
                name: "IX_application_stage_reached_UserId_Stage",
                schema: "analytics",
                table: "application_stage_reached",
                columns: new[] { "UserId", "Stage" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "application_stage_reached",
                schema: "analytics");
        }
    }
}
