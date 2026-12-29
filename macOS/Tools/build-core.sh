#!/bin/bash
# SPDX-License-Identifier: MPL-2.0
set -euo pipefail
cd "$(dirname "$0")/.."
DEST="$1/MacCore"
MODE="${2:-release}"
mkdir -p "$DEST"
mkdir -p "$1/ForgeTools"
javac -encoding UTF-8 --release 17 -d "$1/ForgeTools" Tools/NormalizeMappings.java
if [[ -n "${PREBUILT_CORE:-}" && "$MODE" != release ]]; then
    /usr/bin/ditto --noextattr --norsrc "$PREBUILT_CORE" "$DEST"
else
    if ! command -v dotnet >/dev/null; then echo '需要 macOS arm64 .NET 10 SDK' >&2; exit 3; fi
    extras=(-v:minimal)
    if [[ "${RESTORED:-0}" == 1 ]]; then extras+=(--no-restore); fi
    dotnet publish CoreHost/PCLLF.MacCore.csproj -m:1 -nr:false -c Release -r osx-arm64 \
        --self-contained true -o "$DEST" -p:DebugType=None -p:DebugSymbols=false \
        -p:UseSharedCompilation=false -p:PathMap="$(cd .. && pwd)=/_/PCLLF" "${extras[@]}" 
    python3 Tools/build-map.py "$DEST/libcubiomes_pcl.dylib"
fi
SIGN=(--sign -)
if [[ "$MODE" == release && -n "${SIGN_IDENTITY:-}" ]]; then
    SIGN=(--sign "$SIGN_IDENTITY" --timestamp --options runtime)
fi
for code in "$DEST/"*.dylib "$DEST/createdump" "$DEST/PCLLF.MacCore"; do
    [[ "$(lipo -archs "$code")" == arm64 ]]
    if [[ "$code" == "$DEST/PCLLF.MacCore" && "$MODE" == release && -n "${SIGN_IDENTITY:-}" ]]; then
        codesign --force "${SIGN[@]}" --entitlements Tools/Core.entitlements "$code"
    else
        codesign --force "${SIGN[@]}" "$code"
    fi
    codesign --verify --strict "$code"
done
[[ -s "$DEST/PCLCS.dll" && -s "$DEST/MeloongCore.dll" && -s "$DEST/PCLLF.MMCC.Core.dll" ]]
"$DEST/PCLLF.MacCore" identity | python3 -c '
import json,sys
d=json.load(sys.stdin)["value"]
assert d["assembly"]=="PCLCS" and d["arch"]=="Arm64" and d["mac"] and d["version"]=="1.8.3" and len(d["resources"])>=7
print("PCLLF",d["version"],d["assembly"],d["arch"],d["runtime"])'
