#!/bin/bash
# Build on macOS with the .NET 10 SDK. Destination Macs need no separate .NET install.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
RID="${1:-osx-arm64}"
VERSION="${2:-1.0.0}"

if [[ "$(uname -s)" != Darwin ]]; then
    echo "Build the macOS disk image on macOS." >&2
    exit 1
fi
case "$RID" in
    osx-arm64|osx-x64) ;;
    *) echo "Usage: $0 [osx-arm64|osx-x64] [major.minor.patch]" >&2; exit 1 ;;
esac
if [[ ! "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    echo "Version must have three numeric parts, for example 1.0.0." >&2
    exit 1
fi
for tool in dotnet hdiutil codesign iconutil sips; do
    command -v "$tool" >/dev/null || { echo "Required tool not found: $tool" >&2; exit 1; }
done

OUT="$ROOT/artifacts/macos"
mkdir -p "$OUT"
WORK="$(mktemp -d "$OUT/.build.XXXXXX")"
trap 'rm -rf "$WORK"' EXIT
STAGE="$WORK/image"
APP="$STAGE/QueryLens.app"
CONTENTS="$APP/Contents"
mkdir -p "$CONTENTS/MacOS" "$CONTENTS/Resources"

# Keep the native Avalonia/Skia/SQLite libraries alongside the bundled runtime.
# Trimming and single-file publishing are deliberately disabled: Dapper and XAML use reflection.
dotnet publish "$ROOT/src/QueryLens.Desktop/QueryLens.Desktop.csproj" \
    --configuration Release --runtime "$RID" --self-contained true \
    -p:UseAppHost=true -p:PublishSingleFile=false -p:PublishTrimmed=false \
    -p:DebugType=None -p:DebugSymbols=false -p:Version="$VERSION" \
    --output "$CONTENTS/MacOS"

cp "$ROOT/packaging/macos/Info.plist" "$CONTENTS/Info.plist"
/usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString $VERSION" "$CONTENTS/Info.plist"
/usr/libexec/PlistBuddy -c "Set :CFBundleVersion $VERSION" "$CONTENTS/Info.plist"
plutil -lint "$CONTENTS/Info.plist"

ICONSET="$WORK/QueryLens.iconset"
mkdir -p "$ICONSET"
for size in 16 32 128 256 512; do
    sips -z "$size" "$size" "$ROOT/src/QueryLens.Desktop/Assets/icon.png" \
        --out "$ICONSET/icon_${size}x${size}.png" >/dev/null
    double=$((size * 2))
    sips -z "$double" "$double" "$ROOT/src/QueryLens.Desktop/Assets/icon.png" \
        --out "$ICONSET/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$ICONSET" -o "$CONTENTS/Resources/QueryLens.icns"
chmod +x "$CONTENTS/MacOS/QueryLens.Desktop"

# Local ad-hoc signature only, NOT a Developer ID signature or notarization.
codesign --force --deep --sign - "$APP"
codesign --verify --deep --strict --verbose=2 "$APP"
ln -s /Applications "$STAGE/Applications"
cp "$ROOT/packaging/macos/INSTALL.txt" "$STAGE/INSTALL.txt"

NAME="QueryLens-$VERSION-$RID.dmg"
hdiutil create -volname "QueryLens $VERSION" -srcfolder "$STAGE" \
    -format UDZO -ov "$WORK/$NAME"
hdiutil verify "$WORK/$NAME"
mv -f "$WORK/$NAME" "$OUT/$NAME"
(cd "$OUT" && shasum -a 256 "$NAME" > "$NAME.sha256")
printf '\nCreated: %s\nLocal ad-hoc build: not Developer ID signed or notarized.\n' "$OUT/$NAME"
