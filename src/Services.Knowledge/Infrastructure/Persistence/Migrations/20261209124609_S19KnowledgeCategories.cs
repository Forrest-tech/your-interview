using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace YourInterview.Services.Knowledge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S19KnowledgeCategories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CategoryId",
                schema: "knowledge",
                table: "knowledge_items",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateTable(
                name: "knowledge_categories",
                schema: "knowledge",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_knowledge_categories", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_knowledge_items_CategoryId",
                schema: "knowledge",
                table: "knowledge_items",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_knowledge_items_UserId_CategoryId",
                schema: "knowledge",
                table: "knowledge_items",
                columns: new[] { "UserId", "CategoryId" });

            migrationBuilder.CreateIndex(
                name: "IX_knowledge_categories_UserId_NormalizedName_Active",
                schema: "knowledge",
                table: "knowledge_categories",
                columns: new[] { "UserId", "NormalizedName" },
                unique: true,
                filter: "NOT \"IsDeleted\"");

            // S19 数据回填(同一事务内、先于外键):
            //  0. 空白主题统一为 Uncategorized(与 KnowledgeItem.SetTopic(null) 落值一致)。
            //  1. 按 (用户, 归一名 = lower(trim(Topic))) 分组;显示名取卡片数最多的写法,并列取最早创建的。
            //  2. 并入 tech_stack_categories 中尚无对应分组的空分类(同样归一)。
            //  3. 每个有卡片或空分类的用户保证存在 Uncategorized。
            //  4. 卡片按归一名挂到分类上,Topic 副本改写为分类显示名。
            //  5. 仍指向占位 Guid 的卡片存在则整体中止(绝不留下悬空外键)。
            // TechStackCategory 表保留不删(S30 再删)。
            migrationBuilder.Sql("""
                UPDATE knowledge.knowledge_items SET "Topic" = 'Uncategorized' WHERE trim("Topic") = '';

                INSERT INTO knowledge.knowledge_categories
                    ("Id", "UserId", "Name", "NormalizedName", "SortOrder", "CreatedAt", "UpdatedAt", "IsDeleted")
                SELECT gen_random_uuid(), g."UserId", g."Name", g."Norm",
                       ROW_NUMBER() OVER (PARTITION BY g."UserId" ORDER BY g."Norm"),
                       now(), NULL, false
                FROM (
                    SELECT DISTINCT ON (c."UserId", c."Norm") c."UserId", c."Name", c."Norm"
                    FROM (
                        SELECT "UserId", trim("Topic") AS "Name", lower(trim("Topic")) AS "Norm",
                               count(*) AS cnt, min("CreatedAt") AS first_at
                        FROM knowledge.knowledge_items
                        GROUP BY "UserId", trim("Topic"), lower(trim("Topic"))
                    ) c
                    ORDER BY c."UserId", c."Norm", c.cnt DESC, c.first_at ASC
                ) g;

                -- 每个 (用户, 归一名) 只插一条：同一语句内 NOT EXISTS 看不到本语句新插入的行，
                -- 大小写变体（如 Redis / redis）必须先在子查询里去重，否则唯一索引冲突、迁移整体回滚。
                INSERT INTO knowledge.knowledge_categories
                    ("Id", "UserId", "Name", "NormalizedName", "SortOrder", "CreatedAt", "UpdatedAt", "IsDeleted")
                SELECT gen_random_uuid(), d."UserId", d."Name", d."Norm",
                       (SELECT coalesce(max(k."SortOrder"), 0) FROM knowledge.knowledge_categories k
                         WHERE k."UserId" = d."UserId")
                       + row_number() OVER (PARTITION BY d."UserId" ORDER BY d."CreatedAt"),
                       now(), NULL, false
                FROM (
                    SELECT DISTINCT ON (t."UserId", lower(trim(t."Name")))
                           t."UserId", trim(t."Name") AS "Name", lower(trim(t."Name")) AS "Norm", t."CreatedAt"
                    FROM knowledge.tech_stack_categories t
                    WHERE NOT t."IsDeleted"
                      AND NOT EXISTS (
                          SELECT 1 FROM knowledge.knowledge_categories k
                          WHERE k."UserId" = t."UserId" AND k."NormalizedName" = lower(trim(t."Name")))
                    ORDER BY t."UserId", lower(trim(t."Name")), t."CreatedAt"
                ) d;

                INSERT INTO knowledge.knowledge_categories
                    ("Id", "UserId", "Name", "NormalizedName", "SortOrder", "CreatedAt", "UpdatedAt", "IsDeleted")
                SELECT gen_random_uuid(), u."UserId", 'Uncategorized', 'uncategorized',
                       (SELECT coalesce(max(k."SortOrder"), 0) FROM knowledge.knowledge_categories k
                         WHERE k."UserId" = u."UserId") + 1,
                       now(), NULL, false
                FROM (
                    SELECT "UserId" FROM knowledge.knowledge_items
                    UNION
                    SELECT "UserId" FROM knowledge.tech_stack_categories
                ) u
                WHERE NOT EXISTS (
                    SELECT 1 FROM knowledge.knowledge_categories k
                    WHERE k."UserId" = u."UserId" AND k."NormalizedName" = 'uncategorized');

                UPDATE knowledge.knowledge_items i
                SET "CategoryId" = c."Id", "Topic" = c."Name"
                FROM knowledge.knowledge_categories c
                WHERE c."UserId" = i."UserId" AND c."NormalizedName" = lower(trim(i."Topic"));

                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM knowledge.knowledge_items
                               WHERE "CategoryId" = '00000000-0000-0000-0000-000000000000') THEN
                        RAISE EXCEPTION 'S19: knowledge_items without a category remain; aborting';
                    END IF;
                END $$;
                """);

            migrationBuilder.Sql("""
                ALTER TABLE knowledge.knowledge_items ALTER COLUMN "CategoryId" DROP DEFAULT;
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_knowledge_items_knowledge_categories_CategoryId",
                schema: "knowledge",
                table: "knowledge_items",
                column: "CategoryId",
                principalSchema: "knowledge",
                principalTable: "knowledge_categories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_knowledge_items_knowledge_categories_CategoryId",
                schema: "knowledge",
                table: "knowledge_items");

            migrationBuilder.DropTable(
                name: "knowledge_categories",
                schema: "knowledge");

            migrationBuilder.DropIndex(
                name: "IX_knowledge_items_CategoryId",
                schema: "knowledge",
                table: "knowledge_items");

            migrationBuilder.DropIndex(
                name: "IX_knowledge_items_UserId_CategoryId",
                schema: "knowledge",
                table: "knowledge_items");

            migrationBuilder.DropColumn(
                name: "CategoryId",
                schema: "knowledge",
                table: "knowledge_items");
        }
    }
}
