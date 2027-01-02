#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Publish or inspect ModernOnly hosts and make local preview archives. Python >=3.10."""
import argparse
import hashlib
import json
import plistlib
import struct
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


def dependency_inventory(path, rid, sdk):
    """Describe the .deps.json actually shipped, never the developer's global package cache."""
    entry = HOSTS[rid][1]
    deps_file = path / (entry + ".deps.json")
    deps = json.loads(deps_file.read_text(encoding="utf-8-sig"))
    target = deps["targets"][deps["runtimeTarget"]["name"]]
    licenses = REPO / "licenses" / "manifest.json"
    manifest = json.loads(licenses.read_text(encoding="utf-8"))
    catalog = {name: item for item in manifest["components"]
               for name in [item["id"], *item.get("runtimeNames", [])]}
    own = {*SHARED, entry, "PCLCS.Reference", "PCLLF.Platform.Windows"}
    libraries = []
    for key, info in sorted(deps["libraries"].items()):
        name, version = key.rsplit("/", 1)
        item = catalog.get(name)
        if name in own and info["type"] in ("project", "reference"):
            notices = ["LICENCE", "NOTICE.md", "LICENSE-MPL-2.0.txt"]
            source = "https://github.com/DDZmumo/PCL-Living-Fork"
        elif info["type"] == "runtimepack" and name == "runtimepack.Microsoft.NETCore.App.Runtime." + rid:
            notices = ["licenses/dotnet-runtime/LICENSE.TXT", "licenses/dotnet-runtime/THIRD-PARTY-NOTICES.TXT"]
            source = f"https://www.nuget.org/packages/Microsoft.NETCore.App.Runtime.{rid}/{version}"
        elif item:
            notices, source = item["texts"], item["source"]
            for notice in notices:
                if not (REPO / notice).is_file():
                    raise ValueError(f"{key}: missing {notice}")
        else:
            raise ValueError(f"{rid}: {key} is missing from licenses/manifest.json")
        row = target.get(key, {})
        libraries.append({"name": name, "version": version, "kind": info["type"], "source": source,
                          "notices": notices, "packageHash": info.get("sha512") or None,
                          "dependencies": row.get("dependencies", {}),
                          "assets": sorted(asset for group in ("runtime", "resources", "native")
                                           for asset in row.get(group, {}) if not asset.endswith("/_._"))})
    return {"schema": 1, "rid": rid, "host": entry, "sdk": sdk, "depsSha256": sha(deps_file),
            "licensesSha256": sha(licenses), "libraries": libraries,
            "openEvidence": [i["id"] for i in manifest["unresolved"]],
            "embedded": {"font": catalog["HarmonyOS Sans SC"]["texts"], "cubiomes": catalog["cubiomes"]["texts"]}}


def verify(path, rid, *, windows_self_contained=False, macos_app=False):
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
    if macos_app:
        required.update((entry, "libcoreclr.dylib", "libhostfxr.dylib", "libhostpolicy.dylib", "System.Private.CoreLib.dll"))
        for binary in [path / entry, *path.glob("*.dylib")]:
            if not includes_arm64(binary):
                raise ValueError(f"No Apple Silicon slice in {binary.name}")
    if rid == "linux-x64" or windows_self_contained or macos_app:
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
    bundled = rid == "linux-x64" or windows_self_contained or macos_app
    if runtime["tfm"] != "net10.0" or ("includedFrameworks" in runtime) != bundled:
        raise ValueError(f"{rid} has an unexpected runtime mode")
    return {name: sha(path / name) for name in COMMON}


APP = "PCL Living Fork Preview.app"
ICON = REPO / "src/Shared/Desktop/Main/Images/Branding/LivingPCL-256.png"


def includes_arm64(path):
    with path.open("rb") as binary:
        header = binary.read(4096)
    if len(header) < 8:
        return False
    magic, field = struct.unpack_from(">II", header)
    if magic == 0xcffaedfe:  # little-endian Mach-O 64
        return struct.unpack_from("<I", header, 4)[0] == 0x0100000c
    if magic not in (0xcafebabe, 0xcafebabf) or field > 32:
        return False
    step = 20 if magic == 0xcafebabe else 32
    return len(header) >= 8 + field * step and any(
        struct.unpack_from(">I", header, 8 + index * step)[0] == 0x0100000c for index in range(field))


def mac_resources(temp, path):
    entry = HOSTS["osx-arm64"][1]
    libraries = json.loads((path / (entry + ".deps.json")).read_text(encoding="utf-8-sig"))["libraries"]
    version = next(key.split("/", 1)[1] for key in libraries if key.startswith(entry + "/")).split("-")[0]
    metadata = {
        "CFBundleIdentifier": "org.pcllf.ModernPreview",
        "CFBundleName": APP[:-4], "CFBundleDisplayName": APP[:-4],
        "CFBundlePackageType": "APPL", "CFBundleExecutable": entry,
        "CFBundleShortVersionString": version, "CFBundleVersion": version,
        "CFBundleIconFile": "PCLLF.icns", "NSHighResolutionCapable": True,
        "CFBundleURLTypes": [{"CFBundleURLName": "org.pcllf.ModernPreview",
                              "CFBundleURLSchemes": ["pcllf-preview"], "CFBundleTypeRole": "Viewer"}],
        "CFBundleDocumentTypes": [{"CFBundleTypeName": "Modrinth Modpack", "CFBundleTypeRole": "Viewer",
                                   "LSHandlerRank": "Alternate", "LSItemContentTypes": ["com.modrinth.mrpack"]}],
        "UTImportedTypeDeclarations": [{"UTTypeIdentifier": "com.modrinth.mrpack",
                                        "UTTypeConformsTo": ["public.zip-archive"],
                                        "UTTypeTagSpecification": {"public.filename-extension": ["mrpack"]}}],
    }
    plist = temp / "Info.plist"
    plist.write_bytes(plistlib.dumps(metadata))
    yield plist, "Contents/Info.plist"
    # ic08 is a 256x256 PNG. Wrap the existing icon without transcoding.
    png = ICON.read_bytes()
    if not png.startswith(b"\x89PNG") or struct.unpack_from(">II", png, 16) != (256, 256):
        raise ValueError("Expected the shared 256 px icon")
    icon = temp / "PCLLF.icns"
    icon.write_bytes(struct.pack(">4sI4sI", b"icns", len(png) + 16, b"ic08", len(png) + 8) + png)
    yield icon, "Contents/Resources/PCLLF.icns"


def payload(path, rid, temp, macos_app):
    runtime = "Contents/MacOS/" if macos_app else ""
    resources = "Contents/Resources/" if macos_app else ""
    if macos_app:
        yield from mac_resources(temp, path)
    for base, prefix in ((path, ""), (REPO / "licenses", "licenses/")):
        for item in sorted(base.rglob("*")):
            if not item.is_file() or item.suffix == ".pdb":
                continue
            if item.is_symlink():
                raise ValueError(f"Unexpected link in distribution: {item}")
            name = prefix + item.relative_to(base).as_posix()
            if name.startswith("Licenses/"):
                name = "licenses/" + name[len("Licenses/"):]
            yield item, (resources if name.startswith("licenses/") else runtime) + name
    for item in ("LICENCE", "NOTICE.md", "LICENSE-MPL-2.0.txt", "THIRD-PARTY-NOTICES.md"):
        yield REPO / item, resources + item
    for item in ("README.md", "docs/PHASE4-PROGRESS.md", "docs/INSTALL.md", "install.py"):
        yield ROOT / item, resources + item
    if rid == "linux-x64":
        yield ICON, "PCLLF.png"


def archive(path, rid, temp, *, windows_self_contained=False, macos_app=False):
    mode = "app" if macos_app else "standalone" if rid == "linux-x64" or windows_self_contained else "framework"
    root = APP if macos_app else "PCLLF"
    files = list(payload(path, rid, temp, macos_app))
    manifest = temp / "preview.json"
    manifest.write_text(json.dumps({
        "product": "org.pcllf.ModernPreview", "rid": rid, "channel": "preview", "mode": mode,
        "files": {name: sha(src) for src, name in files}
    }, indent=2, sort_keys=True) + "\n", encoding="utf-8")
    files.append((manifest, "Contents/MacOS/preview.json" if macos_app else "preview.json"))
    if len({name.casefold() for _, name in files}) != len(files):
        raise ValueError(f"Duplicate payload paths for {rid}")
    if rid == "win-x64":
        suffix = "-standalone" if windows_self_contained else ""
        dest = temp / f"PCLLF-{rid}-preview{suffix}.zip"
        with zipfile.ZipFile(dest, "w", zipfile.ZIP_DEFLATED, compresslevel=5) as z:
            for src, name in files:
                z.write(src, root + "/" + name)
    else:
        suffix = "-preview-app" if macos_app else "" if rid == "linux-x64" else "-preview"
        dest = temp / f"PCLLF-{rid}{suffix}.tar.gz"
        executable = {"PCLLF.Linux", "createdump", "Contents/MacOS/PCLLF.Desktop.MacOS", "Contents/MacOS/createdump"}
        with tarfile.open(dest, "w:gz", compresslevel=5) as t:
            for src, name in files:
                info = t.gettarinfo(str(src), root + "/" + name)
                info.mode = 0o755 if name in executable else 0o644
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
    parser.add_argument("--macos-app", action="store_true",
                        help="Build a local self-contained arm64 .app, without distribution signing or notarization")
    args = parser.parse_args()
    if args.macos_app and args.rid != ["osx-arm64"]:
        parser.error("--macos-app requires --rid osx-arm64 by itself")
    if args.windows_self_contained and args.rid != ["win-x64"]:
        parser.error("--windows-self-contained requires --rid win-x64 by itself")
    OUT.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=OUT) as staging:
        temp = Path(staging)
        common, paths, reports = None, {}, {}
        sdk = None if args.published else subprocess.check_output(["dotnet", "--version"], text=True).strip()
        for rid in dict.fromkeys(args.rid or HOSTS):
            directory = (args.published or temp) / rid / "PCLLF"
            if not args.published:
                options = ["--self-contained", "true" if rid == "linux-x64" or args.windows_self_contained or args.macos_app else "false"]
                if rid == "osx-arm64":
                    options.append("-p:UseAppHost=" + str(args.macos_app).lower())
                subprocess.run(["dotnet", "publish", str(ROOT / HOSTS[rid][0]), "-r", rid, "-c", "Release",
                                *options, "-p:PCLLFPortablePreview=true", "-p:PublishTrimmed=false", "-p:DebugType=None", "-o", str(directory)],
                               check=True)
            observed = verify(directory, rid, windows_self_contained=args.windows_self_contained, macos_app=args.macos_app)
            if common is not None and observed != common:
                raise ValueError(f"Different shared assemblies in {rid}: {observed.items() - common.items()}")
            common = observed
            reports[rid] = dependency_inventory(directory, rid, sdk)
            paths[rid] = directory
            print(rid, "verified", common[COMMON[0]], flush=True)
        archives = [archive(path, rid, temp, windows_self_contained=args.windows_self_contained, macos_app=args.macos_app) for rid, path in paths.items()]
        checksums = ""
        for rid, a in zip(paths, archives, strict=True):
            digest = sha(a)
            checksums += f"{digest}  {a.name}\n"
            inventory = temp / (a.name + ".dependencies.json")
            reports[rid].update(archive=a.name, archiveSha256=digest)
            inventory.write_text(json.dumps(reports[rid], indent=2, ensure_ascii=False, sort_keys=True) + "\n", encoding="utf-8")
            inventory.replace(OUT / inventory.name)
            a.replace(OUT / a.name)
        sums = "SHA256SUMS" if len(paths) == len(HOSTS) else "SHA256SUMS-" + "-".join(paths)
        if args.windows_self_contained:
            sums += "-standalone"
        if args.macos_app:
            sums += "-app"
            print("Local macOS test bundle only. No distribution signature or notarization.")
        (OUT / sums).write_text(checksums, encoding="ascii", newline="\n")
        print(checksums, end="")


if __name__ == "__main__":
    main()
