using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using YourInterview.Services.Knowledge.Infrastructure.Persistence;

#nullable disable

namespace YourInterview.Services.Knowledge.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// S30 收尾:删除旧分类表 knowledge.tech_stack_categories。
    /// 分类真源已在 S19 迁移中并入 knowledge.knowledge_categories(迁移内已回填),
    /// custom-categories CRUD 端点读写的也是 knowledge_categories。
    /// IF EXISTS:迁移需可重入。Down 不可逆:不恢复表与数据(需从备份恢复)。
    /// </summary>
    [DbContext(typeof(KnowledgeDbContext))]
    [Migration("20261212000000_S30_DropTechStackCategory")]
    public partial class S30_DropTechStackCategory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE IF EXISTS knowledge.tech_stack_categories;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 不可逆:表与数据不回建。需要回退时从备份恢复。
        }
    }
}
