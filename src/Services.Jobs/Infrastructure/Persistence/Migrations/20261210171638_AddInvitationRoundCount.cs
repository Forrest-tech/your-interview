using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace YourInterview.Services.Jobs.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// S11:applications.InvitationRoundCount —— 已登记面试轮次数(邀请轮次号的持久依据)。
    /// 直接切到面试中(RoundNo=0)不计入。存量回填 = 旧口径的历史 Interview 次数,
    /// 保证旧投递的下一轮号与改造前一致(不与 Interviews 已有轮次序号冲突)。
    /// ★ 手工剔除 scaffold 生成的 DropTable/CreateTable(interview_rounds):该表删除须按 S10 约定
    /// 在对账后由 Forrest 同意的独立迁移完成;本迁移不删表。
    /// </summary>
    public partial class AddInvitationRoundCount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "InvitationRoundCount",
                schema: "jobs",
                table: "applications",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.Sql(@"
UPDATE jobs.applications a
SET ""InvitationRoundCount"" = (
    SELECT count(*) FROM jobs.application_status_changes h
    WHERE h.""ApplicationId"" = a.""Id"" AND h.""Status"" = 'Interview');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "InvitationRoundCount",
                schema: "jobs",
                table: "applications");
        }
    }
}
