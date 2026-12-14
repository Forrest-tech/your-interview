using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace YourInterview.Services.Identity.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S08_HasPassword : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "HasPassword",
                schema: "identity",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            // 回填:账号默认视为有密码;Google 自动注册(头像来自 Google)与 Logto 导入(被要求改密的镜像账号)
            // 持有的是随机占位哈希,改为邮箱确认。误判为"无密码"的账号下次密码登录时自动纠正。
            migrationBuilder.Sql("""
                UPDATE identity.users SET "HasPassword" = false
                WHERE "AvatarUrl" LIKE '%googleusercontent.com/%'
                   OR ("MustChangePassword" AND "Id" IN (SELECT "LegacyUserId" FROM identity.logto_user_mapping));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HasPassword",
                schema: "identity",
                table: "users");
        }
    }
}
