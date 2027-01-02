#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Publish or inspect ModernOnly hosts and make local preview archives. Python >=3.10."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import tarfile
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parent
REPO = ROOT.parents[1]
OUT = ROOT / "artifacts"
HOSTS = {
    "linux-x64": ("Linux", "PCLLF.Linux", "Avalonia.X11.dll", "libSkiaSharp.so", "Avalonia.Wayland.dll"),
    "osx-arm64": ("MacOS", "PCLLF.Desktop.MacOS", "Avalonia.Native.dll", "libSkiaSharp.dylib", "libAvaloniaNative.dylib"),
    "win-x64": ("Windows", "PCLLF.Desktop.Windows", "Avalonia.Win32.dll", "libSkiaSharp.dll", "Avalonia.Win32.Automation.dll"),
}
CUBIOMES = {"linux-x64": "libcubiomes_pcl.so", "osx-arm64": "libcubiomes_pcl.dylib", "win-x64": "cubiomes_pcl.dll"}
CORE = ("PCLCS", "PCLLF.Agent.Core", "PCLLF.MMCC.Core", "PCLLF.WorldPreview.Core", "SchematicKit.Core")
SHARED = ("PCLLF.Avalonia.Modern", "PCLLF.Avalonia.Shared", "PCLLF.Desktop.Backend", "PCLLF.Desktop.Platform", *CORE)
COMMON = tuple(name + ".dll" for name in SHARED)


def sha(path):
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def verify_dependencies(deps):
    """Check the actual transitive runtime graph, including indirect references."""
    target = deps["targets"][deps["runtimeTarget"]["name"]]
    edges = {key.split("/", 1)[0]: set(row.get("dependencies", {})) for key, row in target.items()}
    hosts = {entry for _, entry, *_ in HOSTS.values()}
    native_ui = {"Avalonia.Win32", "Avalonia.Native", "Avalonia.Wayland", "Avalonia.X11"}
    for root in SHARED:
        if root not in edges:
            raise ValueError(f"Missing shared project in runtime graph: {root}")
        seen, pending = set(), [root]
        while pending:
            current = pending.pop()
            if current in seen:
                continue
            seen.add(current)
            if current in hosts | native_ui or current.startswith(("PresentationFramework", "PresentationCore",
                                                                    "PCLLF.WPF", "Microsoft.WindowsDesktop.App")):
                raise ValueError(f"{root} depends on a desktop host or platform UI: {current}")
            if not root.startswith("PCLLF.Avalonia.") and current.startswith(("Avalonia", "PCLLF.Avalonia.")):
                raise ValueError(f"{root} has an unexpected frontend dependency: {current}")
            if root in CORE and current.startswith("PCLLF.Desktop."):
                raise ValueError(f"{root} depends on a desktop adapter: {current}")
            pending.extend(edges.get(current, set()) - seen)


def verify(path, rid, *, windows_self_contained=False):
    _, entry, *specific = HOSTS[rid]
    files = {f.name for f in path.rglob("*") if f.is_file()}
    required = {*COMMON, *specific, entry + ".dll", entry + ".deps.json", entry + ".runtimeconfig.json",
                "Avalonia.Skia.dll", "Markdig.dll", "Markdig.txt", "fNbt.dll", "NAudio.dll", "NVorbis.dll"}
    if rid == "linux-x64":
        required.update((entry, "libcoreclr.so"))
    if rid == "win-x64":
        required.add(entry + ".exe")
        if windows_self_contained:
            required.update(("coreclr.dll", "hostfxr.dll", "hostpolicy.dll", "System.Private.CoreLib.dll"))
            for notice in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"):
                if not (path / "Licenses" / "dotnet-runtime" / notice).is_file():
                    raise ValueError(f"Standalone .NET runtime notice missing: {notice}")
    bridge = CUBIOMES[rid]
    if not (path / bridge).is_file() or sha(path / bridge) != sha(REPO / "native/cubiomes_bridge" / (bridge + ".bin")):
        raise ValueError(f"{rid} missing or incorrect cubiomes library")
    if (REPO / "native/cubiomes_bridge/cubiomes_pcl.dll.bin").read_bytes() in (path / "PCLLF.WorldPreview.Core.dll").read_bytes():
        raise ValueError(f"{rid} still embeds the Windows cubiomes payload, publish with -p:PCLLFPortablePreview=true")
    forbidden = {"PresentationFramework.dll", "PresentationCore.dll", "PCLLF.WPF.Core.dll"}
    for other, (_, host, *native) in HOSTS.items():
        if other != rid:
            forbidden.update([host + ".dll", CUBIOMES[other], *native])
    invalid = {name for name in files if name.startswith("PCLLF.") and
               any(word in name.lower() for word in ("classic", ".wpf."))}
    if required - files or forbidden & files or invalid:
        raise ValueError(f"{rid} missing {required - files}, unexpected {forbidden & files | invalid}")
    deps = json.loads((path / (entry + ".deps.json")).read_text(encoding="utf-8-sig"))
    if not deps["runtimeTarget"]["name"].endswith("/" + rid):
        raise ValueError(f"{rid} has a different runtime target")
    verify_dependencies(deps)
    runtime = json.loads((path / (entry + ".runtimeconfig.json")).read_text(encoding="utf-8-sig"))["runtimeOptions"]
    bundled = rid == "linux-x64" or (rid == "win-x64" and windows_self_contained)
    if runtime["tfm"] != "net10.0" or ("includedFrameworks" in runtime) != bundled:
        raise ValueError(f"{rid} has an unexpected runtime mode")
    return {name: sha(path / name) for name in COMMON}


def payload(path):
    for base, prefix in ((path, Path("PCLLF")), (REPO / "licenses", Path("PCLLF/licenses"))):
        for item in sorted(base.rglob("*")):
            if not item.is_file() or item.suffix == ".pdb":
                continue
            name = (prefix / item.relative_to(base)).as_posix().replace("PCLLF/Licenses/", "PCLLF/licenses/")
            yield item, name
    for item in ("LICENCE", "NOTICE.md", "LICENSE-MPL-2.0.txt", "THIRD-PARTY-NOTICES.md"):
        yield REPO / item, "PCLLF/" + item
    yield ROOT / "README.md", "PCLLF/README.md"
    yield ROOT / "docs/PHASE4-PROGRESS.md", "PCLLF/docs/PHASE4-PROGRESS.md"


def archive(path, rid, temp, *, windows_self_contained=False):
    if rid == "win-x64":
        suffix = "-standalone" if windows_self_contained else ""
        dest = temp / f"PCLLF-{rid}-preview{suffix}.zip"
        with zipfile.ZipFile(dest, "w", zipfile.ZIP_DEFLATED, compresslevel=5) as z:
            for src, name in payload(path):
                z.write(src, name)
    else:
        suffix = "" if rid == "linux-x64" else "-preview"
        dest = temp / f"PCLLF-{rid}{suffix}.tar.gz"
        with tarfile.open(dest, "w:gz", compresslevel=5) as t:
            for src, name in payload(path):
                info = t.gettarinfo(str(src), name)
                info.mode = 0o755 if name == "PCLLF/PCLLF.Linux" else 0o644
                info.uid = info.gid = 0
                info.uname = info.gname = ""
                with src.open("rb") as f:
                    t.addfile(info, f)
    return dest


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--published", type=Path, help="Validate existing <root>/<rid>/PCLLF directories")
    parser.add_argument("--rid", choices=HOSTS, action="append", help="Default: all three desktop hosts")
    parser.add_argument("--windows-self-contained", action="store_true",
                        help="Bundle the .NET runtime for the standalone Windows x64 preview")
    args = parser.parse_args()
    if args.windows_self_contained and args.rid != ["win-x64"]:
        parser.error("--windows-self-contained requires --rid win-x64 by itself")
    OUT.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=OUT) as staging:
        temp = Path(staging)
        common, paths = None, {}
        for rid in dict.fromkeys(args.rid or HOSTS):
            directory = (args.published or temp) / rid / "PCLLF"
            if not args.published:
                options = ["--self-contained", "true" if rid == "linux-x64" or args.windows_self_contained else "false"]
                if rid == "osx-arm64":
                    options.append("-p:UseAppHost=false")
                subprocess.run(["dotnet", "publish", str(ROOT / HOSTS[rid][0]), "-r", rid, "-c", "Release",
                                *options, "-p:PCLLFPortablePreview=true", "-p:PublishTrimmed=false", "-p:DebugType=None", "-o", str(directory)],
                               check=True)
            observed = verify(directory, rid, windows_self_contained=args.windows_self_contained)
            if common is not None and observed != common:
                raise ValueError(f"Different shared assemblies in {rid}: {observed.items() - common.items()}")
            common = observed
            paths[rid] = directory
            print(rid, "verified", common[COMMON[0]], flush=True)
        archives = [archive(path, rid, temp, windows_self_contained=args.windows_self_contained) for rid, path in paths.items()]
        checksums = "".join(f"{sha(a)}  {a.name}\n" for a in archives)
        for a in archives:
            a.replace(OUT / a.name)
        sums = "SHA256SUMS" if len(paths) == len(HOSTS) else "SHA256SUMS-" + "-".join(paths)
        if args.windows_self_contained:
            sums += "-standalone"
        (OUT / sums).write_text(checksums, encoding="ascii", newline="\n")
        print(checksums, end="")


if __name__ == "__main__":
    main()
