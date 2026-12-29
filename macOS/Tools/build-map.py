#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
# Follow native/cubiomes_bridge/Build.ps1, including both upstream hashes and the 1.21.5 dispatch.
from pathlib import Path
import hashlib,sys,zipfile,tempfile,subprocess,shutil,os
port=Path(__file__).resolve().parents[1]
base=port.parent/'native/cubiomes_bridge'
source=port/'Vendor'
target=Path(sys.argv[1]).resolve()
target.parent.mkdir(exist_ok=True,parents=True)
def checked(name,expected):
    item=source/name
    if hashlib.sha256(item.read_bytes()).hexdigest()!=expected: raise ValueError('cubiomes archive mismatch '+name)
    return item
def replace(f,old,new):
    text=f.read_text(encoding='utf8')
    if old not in text: raise ValueError('upstream changed '+f.name)
    f.write_text(text.replace(old,new),encoding='utf8')
archive=checked("cubiomes.zip","3ae650d62afe053ba01660865672c9a7c686ac657b94d8879b71f578dcaef5fa")
tables=checked("btree215.h","aed417d0243003ed4ff470de77fa3cbdd3288f2d935b268800dee4593b24af96")
with tempfile.TemporaryDirectory(prefix="PCLLFGeometry-") as folder:
    root=Path(folder)
    with zipfile.ZipFile(archive) as z:
        for name in z.namelist():
            if name.endswith(('.h','.c')): z.extract(name,root)
    src=root/'cubiomes-53b86c8bee85806347d3051b2f43d7ca206f7aba'
    shutil.copyfile(tables,src/'tables/btree215.h')
    replace(src/'biomes.h','    MC_26_1,','    MC_1_21_5,\n    MC_26_1,')
    f=src/'biomenoise.c'
    replace(f,'#include "tables/btree262.h"','#include "tables/btree215.h"\n#include "tables/btree262.h"')
    replace(f,'    static const BiomeTree btree262 = {',"""    static const BiomeTree btree215 = {
        btree215_steps, &btree215_param[0][0], btree215_nodes, btree215_order,
        sizeof(btree215_nodes) / sizeof(uint64_t)
    };
    static const BiomeTree btree262 = {""")
    replace(f,'else if (mc >= MC_1_21_WD)','else if (mc >= MC_1_21_5)\n        bt = &btree215;\n    else if (mc >= MC_1_21_WD)')
    bridge=root/'bridge.c'
    shutil.copyfile(base/'cubiomes_pcl_bridge.c',bridge)
    replace(bridge,'__declspec(dllexport)','__attribute__((visibility("default")))')
    names='noise biomes layers biomenoise generator finders util quadbase'.split()
    options=['clang','-target','arm64-apple-macos13','-dynamiclib','-O2','-fwrapv','-ffp-contract=off','-fvisibility=hidden',
             '-Wl,-install_name,@rpath/libcubiomes_pcl.dylib','-I',str(src)]
    sdk=os.environ.get('SDKROOT')
    if not sdk:
        default=Path(subprocess.check_output(['xcode-select','-p'],text=True).strip())/'SDKs/MacOSX.sdk'
        sdk=str(default) if default.is_dir() else subprocess.check_output(['xcrun','--sdk','macosx','--show-sdk-path'],text=True).strip()
    options+=['-isysroot',sdk]
    subprocess.run([*options,str(bridge),*[str(src/(name+'.c')) for name in names],'-o',str(target)],check=True)
print("Built original LF map engine for macOS arm64")

