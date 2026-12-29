#!/bin/bash
# SPDX-License-Identifier: MPL-2.0
set -euo pipefail
# Keep test and publish processes bounded on Apple Silicon laptops. These
# variables affect build tools only, never a launched Minecraft client.
export DOTNET_PROCESSOR_COUNT="${DOTNET_PROCESSOR_COUNT:-3}"
export MSBUILDDISABLENODEREUSE=1
export DOTNET_CLI_USE_MSBUILD_SERVER=0
cd "$(dirname "$0")"
mode="${1:-release}"
local_key="${2:-}"
if [[ -n "$local_key" && ( "$local_key" != --configure-local-curseforge || "$mode" == test ) ]]; then
  echo 'Usage: ./build.sh release|debug [--configure-local-curseforge] or ./build.sh test' >&2; exit 2
fi
case "$mode" in test|release|debug) ;; *) echo "Use ./build.sh test, release or debug" >&2; exit 2 ;; esac
[[ "$(uname -m)" == arm64 ]] || { echo '需要 Apple Silicon 环境' >&2; exit 1; }
if [[ -z "${DEVELOPER_DIR:-}" && -z "${SDKROOT:-}" && "$(xcode-select -p)" == /Library/Developer/CommandLineTools && -d /Applications/Xcode.app/Contents/Developer ]]; then
  export DEVELOPER_DIR=/Applications/Xcode.app/Contents/Developer
fi
export SDKROOT="${SDKROOT:-$(xcrun --sdk macosx --show-sdk-path)}"
out="${BUILD_DIR:-$PWD/../dist/macos}"
mkdir -p "$out/modules"
out="$(cd "$out" && pwd)"
stage="$(mktemp -d "$out/.workbench.XXXXXXXX")"
trap 'rm -rf "$stage"' EXIT
app="$stage/PCLLF.app"
res="$app/Contents/Resources"
core="$res/Core"
mkdir -p "$app/Contents/MacOS" "$core" "$res/Legal"
flags=(-sdk "$SDKROOT" -swift-version 5 -target arm64-apple-macosx13.0 -module-cache-path "$out/modules" -parse-as-library -j 1)
printf 'import SwiftUI\nstruct Probe { @State private var on = true }\n' | xcrun swiftc "${flags[@]}" -typecheck - || { echo "请指定完整 Xcode 的 DEVELOPER_DIR 和兼容的 SDKROOT" >&2; exit 3; }
version="$(<Resources/Version.txt)"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo 'Resources/Version.txt 应为三段数字版本号' >&2; exit 1; }
dotnet publish Core/Workbench.csproj --configuration Release --runtime osx-arm64 --self-contained -m:1 -nr:false -o "$core" -p:DebugType=None -p:DebugSymbols=false -p:UseSharedCompilation=false -p:Version="$version" -v:q
Tools/Cubiomes/build.sh "$core/libcubiomes_pcl.dylib"
cp Tools/Cubiomes/UPSTREAM.md "$res/Legal/Cubiomes.md"
for file in "$core"/{WorkbenchCore,createdump,*.dylib}; do
  [[ "$(lipo -archs "$file")" == arm64 ]]
  codesign --force --sign - "$file" 2>"$stage/sign.log" || { cat "$stage/sign.log" >&2; exit 1; }
done
assets=Resources/Images
cp "$assets"/Branding/PCLLF.png "$assets"/Blocks/{Fabric,Grass,CommandBlock,Anvil,NeoForge,GoldBlock,CobbleStone}.png "$assets/Skins/Steve.png" "$res/"
cp "$assets"/Heads/{LTCat.jpg,DDZmumo.png,HerobrineXia.png} "$res/"
cp -R "$assets/Links" "$res/Links"
python3 Tools/Sidebar.py "$res"
python3 Tools/Localization.py "$res"
cp Resources/HomePresets.json "$res/"
xcrun clang -fobjc-arc -dynamiclib -framework AppKit -arch arm64 -mmacosx-version-min=13.0 Tools/GameWindow.m -o "$res/GameWindow.dylib"
codesign --force --sign - "$res/GameWindow.dylib"
mkdir -p "$res/Legacy"
javac --release 8 -Xlint:-options -encoding UTF-8 -g:none -d "$res/Legacy" Tools/LegacyBootstrap.java
cp -R Resources/Legal/. "$res/Legal/"
cp Resources/SOURCES.md "$res/Legal/Artwork.md"
cp ../{NOTICE.md,LICENCE,LICENSE,LICENSE-MPL-2.0.txt,THIRD-PARTY-NOTICES.md} "$res/Legal/"
cp ../MeloongCore/LICENSE.txt "$res/Legal/MeloongCore.txt"
cp ../PCLLF.Agent.Core/LICENSE "$res/Legal/PCLLF.Agent.Core.txt"
cp -R ../licenses "$res/Legal/"
runtime="$(python3 - "$core/WorkbenchCore.deps.json" <<'PY'
import sys,json
prefix='runtimepack.Microsoft.NETCore.App.Runtime.osx-arm64/'
print(next(k.split('/')[1] for k in json.load(open(sys.argv[1],encoding='utf-8-sig'))['libraries'] if k.startswith(prefix)))
PY
)"
mkdir "$res/Legal/dotnet"
cp "${NUGET_PACKAGES:-$HOME/.nuget/packages}/microsoft.netcore.app.runtime.osx-arm64/$runtime/"{LICENSE.TXT,THIRD-PARTY-NOTICES.TXT} "$res/Legal/dotnet/"
echo '{}' | "$core/WorkbenchCore" status | grep -q '"core":"PCLCS"'
if [[ "$mode" == test ]]; then
  xcrun clang -arch arm64 -mmacosx-version-min=13.0 Tests/UpdateProbe.c -o "$res/UpdateProbe"
  {
    dotnet run -c Release --project Tests/AccountTests.csproj
    dotnet run -c Release --project Tests/DependencyChecks/DependencyChecks.csproj
    dotnet run -c Release --project Tests/CurseChecks
    if [[ -n "${WORKBENCH_TEST_VOLUME:-}" ]]; then
      # Exercise a real cross-volume move from the system temporary directory.
      # On the second pass the test root itself resides on the other disk.
      PCLLF_TEST_RELOCATION_VOLUME="$WORKBENCH_TEST_VOLUME" dotnet run -c Release --project InstallChecks
      env -u PCLLF_TEST_RELOCATION_VOLUME dotnet run -c Release --no-build --project InstallChecks -- "$WORKBENCH_TEST_VOLUME"
    else
      dotnet run -c Release --project InstallChecks
    fi
  } | tee "$stage/core.log"
  xcrun swiftc "${flags[@]}" -whole-module-optimization -num-threads 1 -Onone -D WORKBENCH_CHECKS PCLLF.SwiftUI.Core/*.swift Tests/*.swift -o "$stage/Checks"
  cp -R "$res/en.lproj" "$res/zh-Hans.lproj" "$stage/"
  "$stage/Checks" "$res" "$out" | tee "$stage/checks.log"
  grep -Eq '^PASS [0-9]+ workbench checks$' "$stage/checks.log" || { echo '工作台检查未运行到结束。' >&2; exit 1; }
  python3 Tools/CheckMigration.py "$stage/core.log" "$stage/checks.log" --out "$out/MigrationChecks.json"
  if [[ "${WORKBENCH_VIDEO:-}" == 1 ]]; then
    grep -q '^PASS motion preview ' "$stage/checks.log" && [[ -s "$out/Motion.mp4" ]] || exit 1
  fi
  exit 0
fi
cp Info.plist "$app/Contents/"
plutil -replace CFBundleShortVersionString -string "$version" "$app/Contents/Info.plist"
defaultClient="$(plutil -extract MicrosoftClientID raw Info.plist)"
client="${PCLLF_CLIENT_ID:-${PCL_MS_CLIENT_ID:-$defaultClient}}"
if [[ -n "$client" && ! "$client" =~ ^[a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12}$ ]]; then echo '无效的 Microsoft 公共客户端 ID' >&2; exit 2; fi
plutil -replace MicrosoftClientID -string "$client" "$app/Contents/Info.plist"
plutil -lint "$app/Contents/Info.plist"
xcrun swiftc -sdk "$SDKROOT" -module-cache-path "$out/modules" Tools/Icon.swift -o "$stage/Icon"
"$stage/Icon" "$res/PCLLF.png" "$stage/Workbench.iconset"
iconutil -c icns "$stage/Workbench.iconset" -o "$res/Workbench.icns"
# Build the application as a consumer of the independent SwiftUI module.
swiftargs=(--package-path "$PWD" --scratch-path "$out/swiftpm" --configuration "$mode" --jobs 2)
xcrun swift build "${swiftargs[@]}" --product Workbench
bin="$(xcrun swift build "${swiftargs[@]}" --show-bin-path)"
cp "$bin/Workbench" "$app/Contents/MacOS/Workbench"
codesign --force --sign - "$app"
codesign --verify --deep --strict --verbose=2 "$app"
if [[ "$local_key" == --configure-local-curseforge ]]; then
  # The signed workbench owns the entry. No secret is put in Info.plist,
  # Swift sources, debug symbols or the application's launch arguments.
  if [[ -t 0 ]]; then
    set +x
    IFS= read -rs -p 'CurseForge API Key (Keychain only): ' local_value
    printf '\n'
    printf '%s\n' "$local_value" | "$app/Contents/MacOS/Workbench" "$local_key"
    unset local_value
  else
    "$app/Contents/MacOS/Workbench" "$local_key"
  fi
fi
if [[ -e "$out/PCLLF.app" ]]; then mv "$out/PCLLF.app" "$(mktemp -d "$out/previous.XXXXXXXX")/PCLLF.app"; fi
mv "$app" "$out/PCLLF.app"
echo "Built $out/PCLLF.app"
