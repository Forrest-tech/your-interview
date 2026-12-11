using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace YourInterview.Services.AiGateway.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S03_SpeechSettingsAndEncryption : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "speech_settings",
                schema: "aigateway",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    KeyCipher = table.Column<string>(type: "text", nullable: false),
                    Region = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Endpoint = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_speech_settings", x => x.UserId);
                });

            // S03 一次性复制:Assessment 的 speech_settings -> 本库 aigateway.speech_settings。
            // 仅当两个 schema 同库存在时执行(IF 守卫);复制过来的值仍是旧明文,
            // 由 CredentialReencryptionService(开关 Credentials:ReencryptOnStartup)改写为 v1: 密文。
            // ON CONFLICT 保证重复执行不重复插入。
            migrationBuilder.Sql(@"
DO $$
BEGIN
  IF to_regclass('assessment.speech_settings') IS NOT NULL THEN
    INSERT INTO aigateway.speech_settings (""UserId"", ""KeyCipher"", ""Region"", ""Endpoint"", ""UpdatedAt"")
    SELECT s.""UserId"", s.""Key"", s.""Region"", s.""Endpoint"", s.""UpdatedAt""
    FROM assessment.speech_settings s
    ON CONFLICT (""UserId"") DO NOTHING;
  END IF;
END $$;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "speech_settings",
                schema: "aigateway");
        }
    }
}
