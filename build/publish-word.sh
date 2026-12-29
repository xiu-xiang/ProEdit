#!/usr/bin/env bash
# F31 Word 桌面应用 self-contained 目录发布脚本（不启用裁剪/单文件，避免额外变量）。
# 用法: bash build/publish-word.sh <rid> [output-root]
# 例:   bash build/publish-word.sh win-x64 artifacts/word
set -euo pipefail

RID="${1:?用法: publish-word.sh <rid> [output-root]}"
case "$RID" in
  win-x64|linux-x64|osx-arm64|osx-x64) ;;
  *)
    echo "不支持的 RID: $RID（当前候选仅 win-x64/linux-x64/osx-arm64/osx-x64）" >&2
    exit 2
    ;;
esac

OUTPUT_ROOT="${2:-artifacts/word}"
PROJECT="${WORD_APP_PROJECT:-src/ProEdit.Word.App/ProEdit.Word.App.csproj}"
OUTPUT_DIR="$OUTPUT_ROOT/$RID"
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

if [ ! -f "$REPO_ROOT/$PROJECT" ]; then
  echo "找不到 Word.App 项目: $REPO_ROOT/$PROJECT" >&2
  exit 1
fi

cd "$REPO_ROOT"
rm -rf "$OUTPUT_DIR"
mkdir -p "$OUTPUT_DIR"

dotnet restore "$PROJECT" -r "$RID"
dotnet publish "$PROJECT" -c Release -r "$RID" --self-contained true \
  -p:PublishTrimmed=false -p:PublishSingleFile=false \
  -p:DebugType=None -p:DebugSymbols=false \
  -o "$OUTPUT_DIR"

# 发布清单：禁止测试文档、日志、证书与恢复副本混入产物。
find "$OUTPUT_DIR" -type f \( \
  -name '*.pdb' -o -name '*.docx' -o -name '*.docm' -o -name '*.log' \
  -o -name '*.pfx' -o -name '*.p12' -o -name '*.trx' \) -delete

COMMIT="$(git rev-parse --short HEAD 2>/dev/null || echo unknown)"
SDK="$(dotnet --version 2>/dev/null || echo unknown)"
VERSION="$(sed -n 's:.*<VersionPrefix>\(.*\)</VersionPrefix>.*:\1:p' Directory.Build.props | head -1)"
VERSION="${VERSION:-unknown}"

cat > "$OUTPUT_DIR/publish-manifest.txt" <<EOF
product=ProEdit.Word.App
version=$VERSION
commit=$COMMIT
sdk=$SDK
rid=$RID
published_utc=$(date -u +%Y-%m-%dT%H:%M:%SZ)
self_contained=true
trimmed=false
single_file=false
signing=未签名测试构建（签名、公证与分发凭据由发布环境提供）
known_limitations=未在本脚本内验证无 SDK 机器启动、真实屏幕阅读器、打印队列与系统原生依赖；发布前需在目标 OS 实机验证。
EOF

if command -v sha256sum >/dev/null 2>&1; then
  (cd "$OUTPUT_DIR" && find . -type f ! -name 'SHA256SUMS.txt' | LC_ALL=C sort | xargs sha256sum > SHA256SUMS.txt)
else
  (cd "$OUTPUT_DIR" && find . -type f ! -name 'SHA256SUMS.txt' | LC_ALL=C sort | xargs shasum -a 256 > SHA256SUMS.txt)
fi

echo "published $RID -> $OUTPUT_DIR"
