#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Carry the original LF notices, the pinned compatibility sources, and the actual runtime notices."""
from pathlib import Path
import json, shutil, sys, os, zipfile
port = Path(__file__).resolve().parents[1]
root = port.parent
out = Path(sys.argv[1]).absolute()
out.mkdir(parents=True,exist_ok=True)

def copy(src,rel):
    dest = out / rel
    dest.parent.mkdir(parents=True,exist_ok=True)
    if src.is_symlink() or not src.is_file():
        raise ValueError('Missing notice '+str(src))
    shutil.copyfile(src,dest)

for rel in ('LICENCE','LICENSE-MPL-2.0.txt','NOTICE.md','THIRD-PARTY-NOTICES.md',
            'MeloongCore/LICENSE.txt','docs/licensing-audit.md','modern/Main/SOURCE_PROVENANCE.md'):
    copy(root/rel,rel)
for folder in ('licenses','modern/ThirdParty'):
    for file in sorted((root/folder).rglob('*')):
        if file.is_file() and file.name!='.DS_Store':
            copy(file,file.relative_to(root))
source = root/'modern/ThirdParty/HMCLTransformerDiscoveryService'
with zipfile.ZipFile(out/(source.name+'.zip'),'w',zipfile.ZIP_DEFLATED) as archive:
    for path in sorted(source.rglob('*')):
        if path.is_file() and path.name!='.DS_Store':
            archive.write(path,path.relative_to(source.parent))
    if not any(f.endswith('.java') for f in archive.namelist()):
        raise ValueError('Missing corresponding Java source')

with zipfile.ZipFile(port/'Vendor/cubiomes.zip') as archive:
    name = next(n for n in archive.namelist() if Path(n).name in ('LICENSE','LICENSE.txt'))
    (out/'cubiomes-LICENSE.txt').write_bytes(archive.read(name))

deps = json.loads((out.parent/'MacCore/PCLLF.MacCore.deps.json').read_text(encoding='utf-8-sig'))['libraries']
pkg = 'Microsoft.NETCore.App.Runtime.osx-arm64'
version = next(n.split('/')[1] for n in deps if n.startswith('runtimepack.'+pkg+'/'))
folder = Path(os.getenv('NUGET_PACKAGES',str(Path.home()/'.nuget/packages')))/pkg.lower()/version
for name in ['LICENSE.TXT','THIRD-PARTY-NOTICES.TXT']:
    copy(folder/name,Path('dotnet')/name)
(out/'MacCore-dependencies.txt').write_text('\n'.join(sorted(deps))+'\n',encoding='utf8')
copy(port/'Notices/README.txt','README.txt')
print('LF, .NET and third-party notices packaged. Runtime '+version)
