# S18 行数基线（改动前）

- 记录日期：2026-12-11
- 数据来源：**测试库**（容器 `yourinterview-postgres-test`，宿主 127.0.0.1:5434，库 `yourinterview`）。**不是真实库，未查询 5432。**
- 计数脚本：`docs/plans/2026-12-module-review/evidence/S18-row-count.sql`（只读，事务级 `default_transaction_read_only = on`，仅 SELECT）
- 执行命令：

  ```bash
  docker exec -i yourinterview-postgres-test psql -U postgres -d yourinterview -v ON_ERROR_STOP=1 -X -f - < docs/plans/2026-12-module-review/evidence/S18-row-count.sql
  ```

- 基线（测试库）：

  | 表 | 行数 |
  |---|---|
  | interviews.actions | 0 |
  | knowledge.review_activities | 0 |
  | knowledge.tech_stack_categories | 0 |

- 说明：测试库这三张表当前为空，因此该基线**不能证明真实库的数据未被改动**。真实库的前后对比需要 Forrest 在真实库（5432）上用同一 SQL 执行一次改动前、一次改动后，并把数字记入本文件。本次未在真实库上计数。
- 代码层面：本 PR 未改动任何产品代码，也未对任何库执行写操作。
