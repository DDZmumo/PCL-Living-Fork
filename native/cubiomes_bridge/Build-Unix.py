#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Build the Linux x64 and Apple Silicon cubiomes bridges with Zig 0.14.1."""
import argparse
import hashlib
from pathlib import Path
import shutil
import subprocess
import tempfile
from urllib.request import urlopen
import zipfile

ROOT = Path(__file__).resolve().parent
REV = "53b86c8bee85806347d3051b2f43d7ca206f7aba"
TREE = "ca9fcb4e2b4f29a88b15a19fe1f00a73bf503ec2"
TARGETS = {
    "linux-x64": ("x86_64-linux-gnu.2.28", "libcubiomes_pcl.so"),
    "osx-arm64": ("aarch64-macos.12.0", "libcubiomes_pcl.dylib"),
}


def pinned(cache, name, url, digest):
    path = cache / name
    if not path.is_file():
        with urlopen(url, timeout=60) as response:
            data = response.read(8 * 1024 * 1024)
        if hashlib.sha256(data).hexdigest() != digest:
            raise ValueError(f"Unexpected upstream content for {name}")
        path.write_bytes(data)
    if hashlib.sha256(path.read_bytes()).hexdigest() != digest:
        raise ValueError(f"Unexpected cached content for {name}")
    return path


def replace(source, before, after):
    text = source.read_text(encoding="utf-8")
    if text.count(before) != 1:
        raise ValueError(f"Unexpected cubiomes source at {source.name}")
    source.write_text(text.replace(before, after), encoding="utf-8", newline="\n")


def prepare(cache, work):
    # Match Build.ps1, including the 1.21.5 pale garden and 26.2 trees.
    archive = pinned(cache, "cubiomes.zip", f"https://codeload.github.com/Cubitect/cubiomes/zip/{REV}",
                     "3ae650d62afe053ba01660865672c9a7c686ac657b94d8879b71f578dcaef5fa")
    table = pinned(cache, "btree215.h",
                   f"https://raw.githubusercontent.com/Cubitect/cubiomes/{TREE}/tables/btree215.h",
                   "aed417d0243003ed4ff470de77fa3cbdd3288f2d935b268800dee4593b24af96")
    with zipfile.ZipFile(archive) as package:
        package.extractall(work)
    src = work / ("cubiomes-" + REV)
    shutil.copyfile(table, src / "tables/btree215.h")
    replace(src / "biomes.h", "    MC_26_1,", "    MC_1_21_5,\n    MC_26_1,")
    noise = src / "biomenoise.c"
    replace(noise, '#include "tables/btree262.h"', '#include "tables/btree215.h"\n#include "tables/btree262.h"')
    replace(noise, "    static const BiomeTree btree262 = {", """    static const BiomeTree btree215 = {
        btree215_steps, &btree215_param[0][0], btree215_nodes, btree215_order,
        sizeof(btree215_nodes) / sizeof(uint64_t)
    };
    static const BiomeTree btree262 = {""")
    replace(noise, "else if (mc >= MC_1_21_WD)",
            "else if (mc >= MC_1_21_5)\n        bt = &btree215;\n    else if (mc >= MC_1_21_WD)")
    shutil.copyfile(ROOT / "cubiomes_pcl_bridge.c", src / "cubiomes_pcl_bridge.c")
    return src


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--zig", default="zig")
    parser.add_argument("--cache", type=Path, default=ROOT.parents[1] / "artifacts/world-preview")
    parser.add_argument("--rid", choices=TARGETS, action="append")
    parser.add_argument("--out", type=Path, default=ROOT)
    args = parser.parse_args()
    if subprocess.check_output([args.zig, "version"], text=True).strip() != "0.14.1":
        parser.error("Use Zig 0.14.1 for the pinned native builds")
    args.cache.mkdir(exist_ok=True, parents=True)
    args.out.mkdir(exist_ok=True, parents=True)
    with tempfile.TemporaryDirectory() as folder:
        src = prepare(args.cache, Path(folder))
        for rid in args.rid or TARGETS:
            target, name = TARGETS[rid]
            flags = ["-Wl,-install_name,@rpath/" + name] if rid == "osx-arm64" else ["-Wl,-soname," + name]
            subprocess.run([args.zig, "cc", "-target", target, "-shared", "-O2", "-fwrapv", "-ffp-contract=off",
                            "-fPIC", "-fvisibility=hidden", "-s", "-I.", "cubiomes_pcl_bridge.c", "noise.c",
                            "biomes.c", "layers.c", "biomenoise.c", "generator.c", "finders.c", "util.c", "quadbase.c",
                            "-lm", *flags, "-o", name], cwd=src, check=True)
            data = (src / name).read_bytes()
            (args.out / (name + ".bin")).write_bytes(data)
            print(hashlib.sha256(data).hexdigest(), name, flush=True)


if __name__ == "__main__":
    main()
