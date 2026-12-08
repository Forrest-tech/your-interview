#!/usr/bin/env bash
# =============================================================================
# 真实库时间戳备份（module-review 2026-12 · S00 · P1）
#
# 对真实库 yourinterview（容器 yourinterview-postgres）做 pg_dump -Fc，
# 写到仓库**外**的 ../recordings/db-backups/，文件名带时间戳。
# 只读，不改库；不读取也不打印任何密码（容器内 unix socket 连接）。
#
# 用法（仓库根目录）：scripts/backup-real-db.sh
# 之后每次数据迁移（S03、S10、S19、S23、S30）前都必须先跑一次。
# =============================================================================
set -euo pipefail
umask 077   # 备份含全部用户数据：仅属主可读写

REPO="$(cd "$(dirname "$0")/.." && pwd)"
DEST="$REPO/../recordings/db-backups"
CONTAINER="${REAL_DB_CONTAINER:-yourinterview-postgres}"
STAMP="$(date +%Y%m%d-%H%M%S)"
OUT="$DEST/yourinterview-$STAMP.dump"

mkdir -p "$DEST"
chmod 700 "$DEST"   # 备份目录仅属主可访问
trap 'rm -f "$OUT.partial"' EXIT INT TERM   # 任何退出（含中断）都不留半成品
docker exec "$CONTAINER" pg_dump -U postgres -d yourinterview -Fc > "$OUT.partial"
mv "$OUT.partial" "$OUT"
echo "备份完成：$OUT ($(du -h "$OUT" | cut -f1))"
