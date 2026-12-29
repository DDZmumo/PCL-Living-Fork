#!/bin/bash
# SPDX-License-Identifier: MPL-2.0
# This check can run without a system .NET SDK.
set -euo pipefail
APP="${1:?Path to PCLLF.app}"
MODE="${2:---local}"
case "$MODE" in
    --local|--signed|--distribution) ;;
    *) echo "Usage: verify.sh PCLLF.app [--local|--signed|--distribution]" >&2; exit 2 ;;
esac
RES="$APP/Contents/Resources"
CORE="$RES/MacCore"
PLIST="$APP/Contents/Info.plist"
plutil -lint "$PLIST"
codesign --verify --deep --strict --verbose=2 "$APP"
[[ "$(plutil -extract CFBundleShortVersionString raw -o - "$PLIST")" == 1.8.3 ]]
[[ "$(plutil -extract CFBundleExecutable raw -o - "$PLIST")" == PCLLF ]]
[[ "$(plutil -extract LSMinimumSystemVersion raw -o - "$PLIST")" == 13.0 ]]
[[ -s "$RES/ForgeTools/org/pcllf/macos/NormalizeMappings.class" ]]
client="$(plutil -extract MicrosoftClientID raw -o - "$PLIST")"
if [[ -n "$client" ]]; then
    [[ "$client" =~ ^[A-Fa-f0-9]{8}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{12}$ ]]
    echo "Microsoft public application ID present"
fi
if [[ -n "${PCLLF_CLIENT_ID:-}" ]]; then [[ "$client" == "$PCLLF_CLIENT_ID" ]]; fi
if [[ -n "${PCLLF_BUNDLE_ID:-}" ]]; then
    [[ "$(plutil -extract CFBundleIdentifier raw -o - "$PLIST")" == "$PCLLF_BUNDLE_ID" ]]
fi
team=""
check_signer() {
    local info current
    info="$(codesign --display --verbose=4 "$1" 2>&1)"
    if [[ "$MODE" == --local ]]; then
        if [[ "$1" == "$APP" && "$info" == *"Signature=adhoc"* ]]; then
            echo "本机构建仅有临时签名，尚未通过 Developer ID 与公证检查。"
        fi
        return 0
    fi
    current="$(printf '%s\n' "$info" | sed -n 's/^TeamIdentifier=//p')"
    if [[ "$info" != *"Authority=Developer ID Application:"* || "$info" != *"Timestamp="* ||
          "$info" != *"runtime)"* || ! "$current" =~ ^[A-Z0-9]{10}$ ]]; then
        echo "发布签名检查失败，请检查 Developer ID Application、时间戳及强化运行时。文件 $1" >&2
        exit 1
    fi
    if [[ -z "$team" ]]; then team="$current"; fi
    [[ "$current" == "$team" ]] || { echo "签名团队不一致。文件 $1" >&2; exit 1; }
}
check_signer "$APP"
count=0
for bin in "$APP/Contents/MacOS/PCLLF" "$CORE/PCLLF.MacCore" "$CORE/createdump" "$CORE/"*.dylib; do
    [[ -f "$bin" && ! -L "$bin" && "$(lipo -archs "$bin")" == arm64 ]]
    codesign --verify --strict "$bin"
    if [[ "$MODE" != --local ]]; then check_signer "$bin"; fi
    count=$((count+1))
done
echo "Verified $count signed arm64 Mach-O files"
[[ -s "$RES/Images/Heads/Pumivicteap.jpeg" ]]
[[ -s "$RES/PCLLF.icns" && -s "$RES/Images/Branding/PCLLF.svg" && -s "$CORE/libcubiomes_pcl.dylib" ]]
[[ -s "$RES/Guide.txt" && -s "$RES/Notices/HMCLTransformerDiscoveryService.zip" && -s "$RES/Notices/dotnet/THIRD-PARTY-NOTICES.TXT" ]]
python3 - "$RES" <<'PY'
import base64,hashlib,json,subprocess,sys,zipfile,plistlib
from pathlib import Path
r=Path(sys.argv[1])
plist=plistlib.loads((r.parent/"Info.plist").read_bytes())
target=tuple(int(i) for i in plist["LSMinimumSystemVersion"].split(".")[:2])
native=(r.parent/"MacOS/PCLLF").read_bytes()
for marker in (b'PCLLF_GLASS_CHECK',b'PCLLF_INTERACTION_CHECK',b'PCLLF_MAP_CHECK',b'PCLLF_WORKBENCH_CHECK',b'PCLLF_TEST_WALL',
               b'PCLLF_TEST_SKIN',b'PCLLF_SHELLS',b'PCLLF_TEST_FORGE',b'PCLLF_TEST_MANIFEST',b'PCLLF_PREVIEWS',b'PCLLF_FORGE_FIXTURES',
               b'No local fixture for',b'Unexpected account request',b'test-first',b'AccountFixture'):
    assert marker not in native,'a test-only code path was included in the app'
core_dir=r/"MacCore"
images=[r.parent/"MacOS/PCLLF",core_dir/"PCLLF.MacCore",core_dir/"createdump",*core_dir.glob("*.dylib")]
for executable in images:
    commands=subprocess.check_output(["otool","-l",str(executable)],text=True).splitlines()
    minimum=next(line.split()[1] for line in commands if line.strip().startswith("minos "))
    assert tuple(map(int,minimum.split(".")[:2]))<=target,(executable.name,minimum)
print("Mach-O deployment targets checked",len(images))
mapper=(r/"ForgeTools/org/pcllf/macos/NormalizeMappings.class").read_bytes()
assert mapper[:4]==bytes.fromhex("cafebabe") and int.from_bytes(mapper[6:8],"big")==61
read=lambda name:json.loads((r/name).read_text(encoding='utf8'))
def core(op,args=None):
    p=subprocess.run([str(r/'MacCore/PCLLF.MacCore'),op],input=json.dumps(args or {}).encode(),capture_output=True,timeout=45,check=True)
    return json.loads(p.stdout)['value']
status=core('identity')
assert status['assembly']=='PCLCS' and status['version']=='1.8.3' and status['mac'] and status['arch']=='Arm64'
assert len(status['resources'])>=7
loader_xml='<metadata><groupId>net.neoforged</groupId><artifactId>neoforge</artifactId><versioning><versions><version>21.11.48</version><version>26.2.0.95</version></versions></versioning></metadata>'
assert core('loaders',dict(loader='neoforge',minecraft='26.2',metadata=loader_xml))['versions']==[dict(id='26.2.0.95',version='26.2.0.95',beta=False)]
m=core('map',dict(version='1.21.4',seed='12345',size=128))
assert m['width']==m['height']==128 and len(base64.b64decode(m['pixels']))==128*128*4
m3=core('map',dict(version='1.21.4',seed='12345',x=366,z=131,size=128,scale=0.16,yaw=-36))
assert m3['threeD'] and m3['loaded']>0 and m3['exact']==0 and m3['width']==m3['height']==256
terrain=base64.b64decode(m3['pixels'])
assert len(terrain)==256*256*4 and any(terrain[3::4]) and b'mapSession' in native
ui=read('Classic.json')
assert ui['logo']=='PCL-LF'
assert len([e for e in ui['pages']['GlassLauncherView'] if e['Kind']=='Button' and e.get('Name','').startswith('Nav')])==6
assert all(ui['icons'].get('Glass'+name) for name in ['Play','Heart','Download','Grid','Settings','Link','More'])
assert 'macOS适配负责人'.encode('utf8') in native
assert b'Pumivicteap' in native
assert [r['Text'] for r in ui['pages']['FormMain'] if r.get('Name','').startswith('BtnTitleSelect')]==['启动','下载','收藏','联机','设置','更多']
assert len(read('Help.json'))==40
inputs=read('ClassicSources.json')
assert hashlib.sha256((r/'Images/Heads/Pumivicteap.jpeg').read_bytes()).hexdigest()==inputs['macOS/Assets/Pumivicteap.jpeg']
for source,expected in inputs.items():
    if source.startswith('modern/Main/Images/') and not source.endswith('.xaml'):
        assert hashlib.sha256((r/source[len('modern/Main/'):]).read_bytes()).hexdigest()==expected,source
with zipfile.ZipFile(r/'Notices/HMCLTransformerDiscoveryService.zip') as z:
    assert not z.testzip() and any(n.endswith('.java') for n in z.namelist())
for file in r.rglob('*'):
    assert not file.is_symlink(),file
    assert file.suffix.lower() not in ('.pdb','.exe','.dmg','.mp3','.ogg','.m4a','.aac','.wav','.mrpack','.log','.jar','.lzma','.tsrg'), file
    assert file.name not in ('preferences.json','launcher_accounts.json','options.txt','.DS_Store'),file
print('PCLLF',status['version'],status['runtime'],'verified Glass and Classic tabs, credit, help, art, MacCore and seed renderer')
PY
if [[ "$MODE" == --distribution ]]; then
    xcrun stapler validate "$APP"
    spctl --assess --type execute --verbose=2 "$APP"
    echo "应用的开发者签名、公证票据与本机 Gatekeeper 检查通过。请另行验证最终 DMG 和下载后的首次运行。"
fi
