#!/bin/bash
# Cross-build on macOS/Linux with .NET 10 SDK and NSIS 3 (makensis).
set -euo pipefail
# makensis can crash (std::bad_alloc) on macOS when no locale is set.
export LC_ALL="${LC_ALL:-en_US.UTF-8}"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
VERSION="${1:-1.0.1}"
if [[ ! "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    echo "Usage: $0 [major.minor.patch]" >&2
    exit 1
fi
for tool in dotnet makensis; do
    command -v "$tool" >/dev/null || { echo "Required tool not found: $tool" >&2; exit 1; }
done
OUT="$ROOT/artifacts/windows"
mkdir -p "$OUT"
WORK="$(mktemp -d "$OUT/.build.XXXXXX")"
trap 'rm -rf "$WORK"' EXIT
NAME="QueryLens-$VERSION-win-x64-Setup.exe"

dotnet publish "$ROOT/src/QueryLens.Desktop/QueryLens.Desktop.csproj" \
    --configuration Release --runtime win-x64 --self-contained true \
    -p:UseAppHost=true -p:PublishSingleFile=false -p:PublishTrimmed=false \
    -p:DebugType=None -p:DebugSymbols=false -p:Version="$VERSION" \
    --output "$WORK/publish"

makensis -V3 -WX "-DVERSION=$VERSION" "-DPUBLISH_DIR=$WORK/publish" \
    "-DOUTPUT_FILE=$WORK/$NAME" "-DICON_FILE=$ROOT/src/QueryLens.Desktop/Assets/icon.ico" \
    "$ROOT/packaging/windows/QueryLens.nsi"
mv -f "$WORK/$NAME" "$OUT/$NAME"
if command -v shasum >/dev/null; then
    (cd "$OUT" && shasum -a 256 "$NAME" > "$NAME.sha256")
else
    (cd "$OUT" && sha256sum "$NAME" > "$NAME.sha256")
fi
printf '\nCreated: %s\nUnsigned Windows x64 build. Test installation and launch on Windows before distribution.\n' "$OUT/$NAME"
