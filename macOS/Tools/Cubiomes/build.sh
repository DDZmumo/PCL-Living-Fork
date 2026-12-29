#!/bin/bash
# SPDX-License-Identifier: MPL-2.0
# No downloads or upstream build scripts. Only the pinned translation units and
# this target's bridge are linked into the launcher.
set -euo pipefail
if [[ $# -ne 1 ]]; then echo "usage: build.sh OUTPUT_DYLIB" >&2; exit 2; fi
base="$(cd "$(dirname "$0")" && pwd)"
out="$1"
mkdir -p "$(dirname "$out")"
stage="$(mktemp -d "$(dirname "$out")/.cubiomes.XXXXXXXX")"
trap 'rm -rf "$stage"' EXIT
python3 "$base/prepare.py" "$stage"
inputs=()
for file in noise biomes layers biomenoise generator finders util; do
    inputs+=("$stage/$file.c")
done
xcrun --sdk macosx clang -std=gnu11 -dynamiclib -arch arm64 -mmacosx-version-min=13.0 \
    -fvisibility=hidden -fwrapv -ffp-contract=off -O2 -Wl,-dead_strip \
    -Wl,-install_name,@rpath/libcubiomes_pcl.dylib \
    -I "$stage" "$base/bridge.c" "${inputs[@]}" -o "$stage/libcubiomes_pcl.dylib"
codesign --force --sign - "$stage/libcubiomes_pcl.dylib"
codesign --verify --strict "$stage/libcubiomes_pcl.dylib"
mv "$stage/libcubiomes_pcl.dylib" "$out"
