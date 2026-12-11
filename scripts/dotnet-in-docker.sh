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
#
# IPv4 固定：Docker Desktop（Mac）容器内 host.docker.internal 有时解析成 IPv6，
# Npgsql 报 "Network is unreachable"。容器启动时用 `getent ahostsv4` 把连接串里的
# host.docker.internal 换成它的 IPv4 地址（不写死任何 IP；解析失败则原样保留）。
# 只改 Host，端口安全闸在宿主侧先行检查，不受影响。
# =============================================================================
set -euo pipefail

if [ "$#" -lt 2 ]; then
  echo "用法：scripts/dotnet-in-docker.sh <build|test|ef> <参数...>" >&2
  exit 2
fi

REPO="$(cd "$(dirname "$0")/.." && pwd)"
IMAGE="${DOTNET_IMAGE:-mcr.microsoft.com/dotnet/sdk:8.0}"
TEST_DB_CONNECTION="${TEST_DB_CONNECTION:-Host=host.docker.internal;Port=5434;Database=yourinterview;Username=postgres;Password=postgres;Timeout=60}"

VERB="$1"
shift

case "$VERB" in
  build|test) CMD=(dotnet "$VERB" "$@") ;;
  ef)         CMD=(dotnet ef "$@") ;;
  *) echo "未知子命令：$VERB（只支持 build / test / ef）" >&2; exit 2 ;;
esac

# 容器内若没有 dotnet-ef 则装一次到持久卷（nuget 与工具缓存各一个卷，加速复跑）
# 安全闸：脚本只许连测试库。检查 **生效的**连接串（环境变量 TEST_DB_CONNECTION + 参数），
# 任何端口为 5432、或未显式写明端口（Npgsql 默认 5432）的一律拒绝。
EFFECTIVE="$TEST_DB_CONNECTION $*"
if printf '%s' "$EFFECTIVE" | grep -qiE 'Port *= *5432|:5432([^0-9]|$)'; then
  echo "拒绝：连接串指向真实库端口 5432（本脚本只连测试库 5434）" >&2
  exit 3
fi
if printf '%s' "$TEST_DB_CONNECTION" | grep -qiE 'Host *=' && ! printf '%s' "$TEST_DB_CONNECTION" | grep -qiE 'Port *= *[0-9]+'; then
  echo "拒绝：TEST_DB_CONNECTION 未显式写明 Port（默认会落到 5432）" >&2
  exit 3
fi

INSTALL_EF=0
[ "$VERB" = "ef" ] && INSTALL_EF=1

docker run --rm \
  --add-host=host.docker.internal:host-gateway \
  -e TEST_DB_CONNECTION="$TEST_DB_CONNECTION" \
  -e REQUIRE_TEST_DB=1 \
  -e DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 \
  -e DOTNET_CLI_TELEMETRY_OPTOUT=1 \
  -e DOTNET_NOLOGO=1 \
  -e INSTALL_EF="$INSTALL_EF" \
  -e HOST_UID="$(id -u)" \
  -e HOST_GID="$(id -g)" \
  -v "$REPO":/src \
  -v yi-nuget-cache:/root/.nuget/packages \
  -v yi-dotnet-tools:/root/.dotnet/tools \
  -w /src \
  "$IMAGE" \
  bash -c 'set -e
    HDI_V4="$(getent ahostsv4 host.docker.internal 2>/dev/null | awk "NR==1{print \$1}")"
    if [ -n "$HDI_V4" ]; then
      export TEST_DB_CONNECTION="${TEST_DB_CONNECTION//host.docker.internal/$HDI_V4}"
      args=(); for a in "$@"; do args+=("${a//host.docker.internal/$HDI_V4}"); done
      set -- "${args[@]}"
    else
      echo "警告：host.docker.internal 无 IPv4 解析，连接串保持原样" >&2
    fi
    if [ "$INSTALL_EF" = "1" ] && [ ! -x /root/.dotnet/tools/dotnet-ef ]; then
      dotnet tool install --global dotnet-ef --version "8.*" >/dev/null
    fi
    export PATH="/root/.dotnet/tools:$PATH"
    set +e; "$@"; rc=$?
    # 产物交还宿主用户：容器以 root 运行，bin/obj 不能留成 root 所有
    find /src -type d \( -name bin -o -name obj \) -prune -exec chown -R "$HOST_UID:$HOST_GID" {} + 2>/dev/null
    exit $rc' \
  bash "${CMD[@]}"
