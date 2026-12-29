#!/bin/bash
# SPDX-License-Identifier: MPL-2.0
# Build using ./build.sh release first, with the same BUILD_DIR.
set -euo pipefail
cd "$(dirname "$0")"
BUILD="${BUILD_DIR:-$PWD/build}"
BUILD="$(cd "$BUILD" && pwd)"
APP="$BUILD/PCLLF.app"
OUT="${OUTPUT_DIR:-$BUILD/packages}"
NAME="PCLLF-1.8.3-macOS-arm64"
GUIDE="PCLLF-使用说明.txt"
if [[ -e "$OUT" && -n "$(ls -A "$OUT")" ]]; then
    echo "OUTPUT_DIR 已包含文件，请指定新的空目录。" >&2
    exit 2
fi
mkdir -p "$OUT"
OUT="$(cd "$OUT" && pwd)"
TOOLS="$PWD/Tools"
python3 -c "from ds_store import DSStore; from mac_alias import Alias" || {
    echo "请在打包用的 Python 环境中执行 python3 -m pip install --require-hashes -r Tools/requirements-dmg.txt" >&2
    exit 1
}
CHECK=--local
if [[ -n "${SIGN_IDENTITY:-}" ]]; then CHECK=--signed; fi
"$TOOLS/verify.sh" "$APP" "$CHECK"
STAGE="$(mktemp -d "${TMPDIR:-/private/tmp}/PCLLFPack.XXXXXXXX")"
mkdir -p "$STAGE/volume" "$STAGE/mounted" "$STAGE/unzip"
ditto --noextattr --noacl --norsrc "$APP" "$STAGE/volume/PCLLF.app"
cp "$APP/Contents/Resources/Guide.txt" "$OUT/$GUIDE"
mkdir -p "$STAGE/volume/.background"
touch "$STAGE/volume/.metadata_never_index"
SDK="${SDKROOT:-$(xcode-select -p)/SDKs/MacOSX.sdk}"
if [[ ! -d "$SDK" ]]; then SDK="$(xcrun --sdk macosx --show-sdk-path)"; fi
swiftc -sdk "$SDK" -module-cache-path "${MODULE_CACHE:-$BUILD/cache}" -target arm64-apple-macosx13.0 \
    "$TOOLS/InstallBackground.swift" -o "$STAGE/InstallBackground"
"$STAGE/InstallBackground" "$STAGE/volume/.background/Install.tiff"
ln -s /Applications "$STAGE/volume/Applications"
python3 "$TOOLS/source-zip.py" "$OUT/$NAME-source.zip" "$APP/Contents/Resources"
ditto -c -k --keepParent --norsrc --noextattr --noacl "$APP" "$OUT/$NAME.app.zip"
ditto -x -k --noextattr --noacl --norsrc "$OUT/$NAME.app.zip" "$STAGE/unzip"
"$TOOLS/verify.sh" "$STAGE/unzip/PCLLF.app" "$CHECK"
# Write the Finder alias only once the background has its final HFS+ ID.
VOLUME="$(python3 "$TOOLS/dmg-layout.py" volume-name)"
hdiutil create -volname "$VOLUME" -srcfolder "$STAGE/volume" -fs HFS+ -format UDRW "$STAGE/layout.dmg"
hdiutil attach "$STAGE/layout.dmg" -nobrowse -readwrite -noautoopen -mountpoint "$STAGE/mounted"
trap 'hdiutil detach "$STAGE/mounted"' EXIT
python3 "$TOOLS/dmg-layout.py" create "$STAGE/mounted"
hdiutil detach "$STAGE/mounted"
trap - EXIT
hdiutil convert "$STAGE/layout.dmg" -format UDZO -imagekey zlib-level=8 -o "$OUT/$NAME.dmg"
if [[ -n "${SIGN_IDENTITY:-}" ]]; then
    codesign --timestamp --sign "$SIGN_IDENTITY" "$OUT/$NAME.dmg"
    codesign --verify --verbose "$OUT/$NAME.dmg"
fi
hdiutil verify "$OUT/$NAME.dmg"
hdiutil attach "$OUT/$NAME.dmg" -nobrowse -readonly -mountpoint "$STAGE/mounted"
trap 'hdiutil detach "$STAGE/mounted"' EXIT
python3 "$TOOLS/dmg-layout.py" verify "$STAGE/mounted" "$STAGE/install.alias"
"$STAGE/InstallBackground" verify "$STAGE/install.alias" "$STAGE/mounted/.background/Install.tiff"
"$TOOLS/verify.sh" "$STAGE/mounted/PCLLF.app" "$CHECK"
python3 - "$APP" "$STAGE/mounted/PCLLF.app" "$STAGE/unzip/PCLLF.app" <<'PY'
import hashlib,sys,unicodedata
from pathlib import Path
def contents(app):
    root=Path(app)
    files={}
    for p in root.rglob('*'):
        assert not p.is_symlink(),p
        if not p.is_file():continue
        key=unicodedata.normalize('NFC',p.relative_to(root).as_posix())
        assert key not in files,key
        files[key]=hashlib.sha256(p.read_bytes()).digest()
    return files
source,dmg,archive=map(contents,sys.argv[1:])
assert source and source==dmg==archive,'Application files differ across formats'
print('All application files identical in source build, DMG and ZIP:',len(source))
PY
hdiutil detach "$STAGE/mounted"
trap - EXIT
cd "$OUT"
shasum -a 256 "$NAME.dmg" "$NAME.app.zip" "$NAME-source.zip" "$GUIDE" > SHA256SUMS.txt
shasum -a 256 -c SHA256SUMS.txt
echo "Validated packages in $OUT"
echo "Temporary validation tree $STAGE"
