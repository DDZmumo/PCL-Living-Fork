#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Package just this build and the original LF inputs it uses. No build trees or player files."""
from pathlib import Path
import hashlib,json,stat,sys,zipfile
root = Path(__file__).resolve().parents[2]
target = Path(sys.argv[1]).resolve()
resources = Path(sys.argv[2]).resolve()
prefix = 'PCLLF-1.8.3-macOS-arm64-source'
files = {}
def add(path):
    file = root/path
    if file.is_symlink() or not file.is_file(): raise ValueError('missing input '+str(path))
    rel = file.relative_to(root).as_posix()
    if rel.startswith('/') or '..' in rel.split('/'): raise ValueError(path)
    files[rel] = file

for path in ['LICENCE','LICENSE-MPL-2.0.txt','NOTICE.md','THIRD-PARTY-NOTICES.md','README.md','global.json',
             'docs/licensing-audit.md','MeloongCore/LICENSE.txt','Plain Craft Launcher 2/Resources/Help.zip',
             'native/cubiomes_bridge/Build.ps1','native/cubiomes_bridge/cubiomes_pcl_bridge.c']:
    add(path)
def include(folder,extensions):
    for p in sorted((root/folder).rglob('*')):
        relative = p.relative_to(root)
        if set(relative.parts).intersection({'build','bin','obj','.git','.vs','.vscode','.build','__pycache__','dist','artifacts','DerivedData'}): continue
        if any(s.startswith('.') and s!='.gitattributes' for s in relative.parts):continue
        if p.is_file() and (extensions is None or p.suffix.lower() in extensions):add(relative)
include('macOS',{'.cs','.csproj','.swift','.sh','.txt','.md','.py','.plist','.entitlements','.h','.java'})
add('macOS/Vendor/cubiomes.zip')
for folder in ['classic','modern/Core','presentation','PCLCS','PCLLF.MMCC.Core','PCLLF.WorldPreview.Core','SchematicKit','MeloongCore/Shared']:
    include(folder,{'.cs','.xaml','.csproj','.md','.targets','.props','.json','.txt','.rsp'})
include('licenses',{'.txt','.json','.md'})
include('modern/ThirdParty',None)
for source in ['modern/Main/SOURCE_PROVENANCE.md','modern/Main/Application/TerracottaConnection.cs','modern/Main/Glass/GlassSkinRender.cs','PCLLF.WPF.Core/Motion/SpringMotion.cs']:
    add(source)
for jar in ['JavaWrapper','LwjglUnsafeAgent','ModKeybindPatch','authlib-injector']:
    add('PCLCS/Launch/'+jar+'.jar')
classic=json.loads((resources/'ClassicSources.json').read_text(encoding='utf8'))
for name,expected in classic.items():
    add(name)
    if hashlib.sha256(files[name].read_bytes()).hexdigest()!=expected: raise ValueError('Classic input changed '+name)
def write(z,name,data,mode):
    item = zipfile.ZipInfo(prefix+'/'+name,date_time=(2026,12,26,0,0,0))
    item.create_system=3
    item.external_attr=(stat.S_IFREG|mode)<<16
    item.compress_type=zipfile.ZIP_DEFLATED
    z.writestr(item,data)
manifest=[]
target.parent.mkdir(exist_ok=True,parents=True)
with zipfile.ZipFile(target,'w',zipfile.ZIP_DEFLATED,compresslevel=8) as z:
    for name,file in sorted(files.items()):
        data=file.read_bytes()
        if name.startswith('macOS/') and name.endswith(('.swift','.sh','.cs','.py','.md','.txt','.java')) and b'/User'+b's/' in data:
            raise ValueError('absolute local home path in '+name)
        manifest.append(hashlib.sha256(data).hexdigest()+'  '+name)
        write(z,name,data,0o755 if name.endswith('.sh') else 0o644)
    write(z,'SOURCE-SHA256SUMS.txt',('\n'.join(manifest)+'\n').encode('utf8'),0o644)
with zipfile.ZipFile(target) as z:
    assert not z.testzip()
    assert len(z.namelist())==len(files)+1
print('Source verified:',len(files),'files,',len(classic),'Classic inputs')
