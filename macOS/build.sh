#!/bin/bash
# SPDX-License-Identifier: MPL-2.0
# Usage: ./build.sh [release|debug|capture|test]. Requires Apple command line tools on Apple Silicon.
set -euo pipefail
cd "$(dirname "$0")"
ROOT="$PWD"
MODE="${1:-release}"
BUILD="${BUILD_DIR:-$ROOT/build}"
mkdir -p "$BUILD/cache"
BUILD="$(cd "$BUILD" && pwd)"
TOOLCHAIN="$(xcode-select -p)"
if [[ -n "${SDKROOT:-}" ]]; then
    SDK="$SDKROOT"
elif [[ -d "$TOOLCHAIN/SDKs/MacOSX.sdk" ]]; then
    SDK="$TOOLCHAIN/SDKs/MacOSX.sdk"
else
    SDK="$(xcrun --sdk macosx --show-sdk-path)"
fi
# Keep clang's link step and Swift on the same SDK even on Macs with multiple
# installed SDKs (xcrun's highest SDK may not match the selected linker).
export SDKROOT="$SDK"
FLAGS=(-j 4 -sdk "$SDK" -module-cache-path "${MODULE_CACHE:-$BUILD/cache}" -swift-version 5 -target arm64-apple-macosx13.0 -parse-as-library -module-name PCLLF -Xlinker -no_adhoc_codesign)
FILES=(Platform/*.swift Classic/*.swift)
if [[ "$MODE" != release ]]; then FLAGS+=(-whole-module-optimization); fi
TITLE="PCLLF"
IDENTIFIER="${PCLLF_BUNDLE_ID:-org.pcllf.port.macos}"
APPID="${PCLLF_CLIENT_ID:-}"
if ! [[ "$IDENTIFIER" =~ ^[a-zA-Z][a-zA-Z0-9.-]+$ ]]; then echo "应用标识无效" >&2; exit 2; fi
if [[ -n "$APPID" ]] && ! [[ "$APPID" =~ ^[A-Fa-f0-9]{8}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{12}$ ]]; then echo "Microsoft 客户端 ID 格式无效" >&2; exit 2; fi
case "$MODE" in
 release) FLAGS+=(-O -whole-module-optimization) ;;
 debug) FLAGS+=(-Onone) ;;
 capture) FLAGS+=(-Onone -D CAPTURE); FILES+=(Tests/Capture.swift Tests/GlassInteraction.swift Tests/MapFixture.swift Tests/MapInteraction.swift); TITLE=PCLLFPreview; IDENTIFIER=org.pcllf.port.preview ;;
 smoke)
    shift
    [[ -d "${1:-}" ]] || { echo 'Supply the absolute path to previously prepared test fixtures.' >&2; exit 2; }
    python3 Tools/compile-classic.py "$BUILD/Resources"
    Tools/build-core.sh "$BUILD/Resources" test
    swiftc "${FLAGS[@]}" -Onone -D PCLLF_TESTS "${FILES[@]}" Tests/Smoke.swift Tests/LoaderSmoke.swift Tests/RetrySmoke.swift -o "$BUILD/PCLLFSmoke" -lz
    codesign --force -s - "$BUILD/PCLLFSmoke"
    "$BUILD/PCLLFSmoke" "$BUILD" "$@"
    exit 0 ;;
 test)
    python3 Tools/compile-classic.py "$BUILD/Resources"
    Tools/build-core.sh "$BUILD/Resources" test
    swiftc "${FLAGS[@]}" -Onone -D PCLLF_TESTS -D PCLLF_OFFLINE_TESTS "${FILES[@]}" Tests/Tests.swift Tests/BridgeChecks.swift Tests/MapFixture.swift Tests/AccountChecks.swift Tests/AdaptationChecks.swift Tests/MapChecks.swift -o "$BUILD/PCLLFTests" -lz
    codesign --force -s - "$BUILD/PCLLFTests"
    "$BUILD/PCLLFTests" "$BUILD"
    exit 0 ;;
 *) echo "Usage: $0 [release|debug|capture|test]" >&2; exit 2 ;;
esac
STAGE="$(mktemp -d "${TMPDIR:-/private/tmp}/PCLLFBuild.XXXXXXXX")"
APP="$STAGE/$TITLE.app"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
BIN="$APP/Contents/MacOS/PCLLF"
swiftc "${FLAGS[@]}" "${FILES[@]}" -o "$BIN" -lz
swiftc -sdk "$SDK" -module-cache-path "${MODULE_CACHE:-$BUILD/cache}" -target arm64-apple-macosx13.0 Tools/Icon.swift -o "$BUILD/MakeIcon"
RES="$APP/Contents/Resources"
python3 Tools/compile-classic.py "$RES"
Tools/build-core.sh "$RES" "$MODE"
python3 Tools/notices.py "$RES/Notices"
cp Guide.txt "$RES/Guide.txt"
"$BUILD/MakeIcon" "$RES/Images/Branding/PCLLF.svg" "$STAGE/PCLLF.iconset"
cp "$STAGE/PCLLF.icns" ../LICENCE ../NOTICE.md ../LICENSE-MPL-2.0.txt ../THIRD-PARTY-NOTICES.md "$APP/Contents/Resources/"
cp Info.plist "$APP/Contents/Info.plist"
plutil -replace CFBundleIdentifier -string "$IDENTIFIER" "$APP/Contents/Info.plist"
plutil -replace MicrosoftClientID -string "$APPID" "$APP/Contents/Info.plist"
plutil -lint "$APP/Contents/Info.plist"
if [[ "$MODE" == release ]]; then strip -x "$BIN"; fi
# Some synced Documents folders attach Finder metadata to a new .app.
# Clean only this disposable build product, never an installed/downloaded app.
xattr -dr com.apple.FinderInfo "$APP" 2>/dev/null || true
xattr -dr com.apple.ResourceFork "$APP" 2>/dev/null || true
if [[ -n "${SIGN_IDENTITY:-}" && "$MODE" == release ]]; then
    codesign --force --timestamp --options runtime --sign "$SIGN_IDENTITY" "$APP"
else
    codesign --force --options runtime --sign - "$APP"
fi
codesign --verify --strict --verbose=2 "$APP"
[[ "$(lipo -archs "$BIN")" == arm64 ]]
if [[ -e "$BUILD/$TITLE.app" ]]; then
    PREVIOUS="$(mktemp -d "$BUILD/previous.XXXXXXXX")"
    mv "$BUILD/$TITLE.app" "$PREVIOUS/$TITLE.app"
fi
mv "$APP" "$BUILD/$TITLE.app"
echo "Build complete: $BUILD/$TITLE.app"
