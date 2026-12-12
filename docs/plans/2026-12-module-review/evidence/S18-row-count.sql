-- S18 行数基线(只读)。用法见 evidence/S18-row-baseline.md。
-- 只做 SELECT,事务级只读;不写库。
SET default_transaction_read_only = on;
SELECT 'interviews.actions'            AS tbl, COUNT(*) AS rows FROM interviews.actions
UNION ALL
SELECT 'knowledge.review_activities'   AS tbl, COUNT(*) AS rows FROM knowledge.review_activities
UNION ALL
SELECT 'knowledge.tech_stack_categories' AS tbl, COUNT(*) AS rows FROM knowledge.tech_stack_categories
ORDER BY tbl;
