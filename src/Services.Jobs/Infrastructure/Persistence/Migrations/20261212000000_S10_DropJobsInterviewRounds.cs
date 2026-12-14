using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using YourInterview.Services.Jobs.Infrastructure.Persistence;

#nullable disable

namespace YourInterview.Services.Jobs.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// S10 收尾:删除 Jobs 侧遗留的轮次投影表 jobs.interview_rounds。
    /// 轮次唯一归属已在 Interviews(interviews.rounds);对账已完成(真实库 2026-12-11 核对,未匹配 0 行)。
    /// IF EXISTS:真实库已手动删除过,迁移需可重入。Down 不恢复数据(备份见 scripts/backup-real-db.sh)。
    /// </summary>
    [DbContext(typeof(JobsDbContext))]
    [Migration("20261212000000_S10_DropJobsInterviewRounds")]
    public partial class S10_DropJobsInterviewRounds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE IF EXISTS jobs.interview_rounds;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 不可逆:数据已迁移到 interviews.rounds。需要回退时从备份恢复。
        }
    }
}
