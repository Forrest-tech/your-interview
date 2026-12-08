#!/usr/bin/env bash
# =============================================================================
# 在 Docker SDK 容器里跑 .NET 8 的 build / test / ef（module-review 2026-12 · S00 · P2）
#
# 宿主机不装 .NET SDK。本脚本用 mcr.microsoft.com/dotnet/sdk:8.0 挂载仓库，
# 并把测试连接串指向 **测试库**（宿主 5434，见 docker-compose.test.yml），
# 绝不连真实库（5432）。
#
# 用法（在仓库根目录执行）：
#   scripts/dotnet-in-docker.sh build  src/YourInterview.sln
#   scripts/dotnet-in-docker.sh test   src/Services.Identity.Tests
#   scripts/dotnet-in-docker.sh ef     database update --project src/Services.Identity --connection "$CS"
#
# 前置：测试库已起（docker compose -p yi-test -f docker-compose.yml -f docker-compose.test.yml up -d postgres）
# 环境变量可覆盖：
#   DOTNET_IMAGE        默认 mcr.microsoft.com/dotnet/sdk:8.0
#   TEST_DB_CONNECTION  默认指向 host.docker.internal:5434 的测试库
# =============================================================================
set -euo pipefail

if [ "$#" -lt 2 ]; then
  echo "用法：scripts/dotnet-in-docker.sh <build|test|ef> <参数...>" >&2
  exit 2
fi

REPO="$(cd "$(dirname "$0")/.." && pwd)"
IMAGE="${DOTNET_IMAGE:-mcr.microsoft.com/dotnet/sdk:8.0}"
TEST_DB_CONNECTION="${TEST_DB_CONNECTION:-Host=host.docker.internal;Port=5434;Database=yourinterview;Username=postgres;Password=postgres}"

VERB="$1"
shift

case "$VERB" in
  build|test) CMD=(dotnet "$VERB" "$@") ;;
  ef)         CMD=(dotnet ef "$@") ;;
  *) echo "未知子命令：$VERB（只支持 build / test / ef）" >&2; exit 2 ;;
esac

# 容器内若没有 dotnet-ef 则装一次到持久卷（nuget 与工具缓存各一个卷，加速复跑）
INSTALL_EF=0
[ "$VERB" = "ef" ] && INSTALL_EF=1

docker run --rm \
  --add-host=host.docker.internal:host-gateway \
  -e TEST_DB_CONNECTION="$TEST_DB_CONNECTION" \
  -e DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 \
  -e DOTNET_CLI_TELEMETRY_OPTOUT=1 \
  -e DOTNET_NOLOGO=1 \
  -e INSTALL_EF="$INSTALL_EF" \
  -v "$REPO":/src \
  -v yi-nuget-cache:/root/.nuget/packages \
  -v yi-dotnet-tools:/root/.dotnet/tools \
  -w /src \
  "$IMAGE" \
  bash -c 'set -e
    if [ "$INSTALL_EF" = "1" ] && [ ! -x /root/.dotnet/tools/dotnet-ef ]; then
      dotnet tool install --tool-path /root/.dotnet/tools dotnet-ef --version "8.*" >/dev/null
    fi
    export PATH="/root/.dotnet/tools:$PATH"
    exec "$@"' \
  bash "${CMD[@]}"
