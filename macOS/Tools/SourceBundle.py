#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Build the standalone macOS source ZIP using the checkout's tracked files.

Stage new files and moves before running. Existing tracked files are read from
the working tree so local code changes are included without requiring a commit.
"""
import argparse
import os
from pathlib import Path
import subprocess
import tempfile
import xml.etree.ElementTree as ET
import zipfile


ROOT = Path(__file__).resolve().parents[2]
PREFIX = "PCLLF-macos-support/"
SOLUTION = "PCL-Living-Fork.macOS.slnx"
CORE = "modern/Core/PCLLF.Core.csproj"
REQUIRED = {
    SOLUTION, CORE, "global.json", "NOTICE.md", "LICENCE", "LICENSE",
    "LICENSE-MPL-2.0.txt", "THIRD-PARTY-NOTICES.md", "licenses/manifest.json",
    "PCLLF.MMCC.Core/LICENSE", "PCLLF.Agent.Core/LICENSE", "MeloongCore/LICENSE.txt",
    "macOS/Info.plist", "macOS/Package.swift", "macOS/build.sh", "macOS/README.md",
    "macOS/App/Workbench.swift", "macOS/PCLLF.SwiftUI.Core/Menu.swift", "macOS/CONTROLS.md", "macOS/PARITY.md",
    "macOS/Tools/Icon.swift", "macOS/Tools/Sidebar.py", "macOS/Tools/SourceBundle.py",
    "macOS/Tools/CheckMigration.py", "macOS/Tools/Localization.py", "macOS/Resources/Localization/en-US.json",
    "macOS/PCLLF.SwiftUI.Core/LocalBuildSession.swift", "macOS/PCLLF.SwiftUI.Core/CurseAccess.swift",
    "PCLLF.Agent.Core/Tools/DarwinWorkspace.cs", "PCLLF.Agent.Core/Tools/DarwinWorkspaceCommit.cs",
    "tests/PCLLF.Agent.Tests/DarwinWorkspaceTests.cs", "macOS/Tools/WorldGenWorker/README.md",
    "macOS/Tests/AgentFixture.py", "macOS/Tools/Cubiomes/bridge.c", "macOS/Tools/Cubiomes/prepare.py",
    "macOS/Tools/WorldGenWorker/build.sh", "macOS/Tools/WorldGenWorker/ClientHashes.json",
    "macOS/Tools/WorldGenWorker/src/Worker.java", "macOS/Tools/WorldGenWorker/src/VanillaLevel.java",
    "macOS/Tools/WorldGenWorker/src/GameSymbols.java",
    "macOS/Resources/Guides.json","macOS/Resources/HomePresets.json",
    "macOS/Tools/LegacyBootstrap.java", "macOS/Tools/GameWindow.m", "macOS/Tests/UpdateProbe.c",
    "macOS/Tools/Cubiomes/build.sh", "macOS/Tools/Cubiomes/SHA256SUMS","macOS/Tools/Cubiomes/UPSTREAM.md",
}
OMIT = {".git", ".github", ".build", ".swiftpm", "__pycache__", "bin", "obj", "dist", "classic"}


def tracked(repo, *paths):
    records = subprocess.check_output(["git", "ls-files", "--stage", "-z", "--", *paths], cwd=repo)
    for entry in records.split(b"\0"):
        if not entry:
            continue
        attributes, name = entry.decode().split("\t", 1)
        mode, _, stage = attributes.split()
        if stage != "0":
            raise ValueError(f"请先解决 Git 冲突 {name}")
        yield (repo / name).relative_to(ROOT).as_posix(), int(mode, 8)


def core_resources():
    # CoreResources.rsp and all of its compiler inputs are explicitly declared
    # by the SDK project. Do not include the retired PCLCS project alongside it.
    project = ROOT / CORE
    for item in ET.parse(project).iter():
        if item.tag in ("CustomAdditionalCompileInputs", "EmbeddedResource"):
            for name in item.attrib["Include"].split(";"):
                path = Path(os.path.normpath(project.parent / name))
                yield path.relative_to(ROOT).as_posix()


def sources():
    shared = ROOT / "MeloongCore"
    if not (shared / ".git").exists():
        raise ValueError("请先执行 git submodule update --init --recursive")
    required = REQUIRED.union(core_resources())
    solution = ET.parse(ROOT / SOLUTION)
    projects = {node.attrib["Path"] for node in solution.iter("Project")}
    required.update(projects)
    required.update(node.attrib["Path"] for node in solution.iter("File"))
    resources = "macOS/Resources" if (ROOT / "macOS/Resources").is_dir() else "macOS/Assets"
    required.update(f"{resources}/{name}" for name in ("Version.txt", "Sidebar.json", "SOURCES.md"))

    paths = dict(tracked(ROOT, "macOS", "PCLCS", "modern/Core", "PCLLF.MMCC.Core", "PCLLF.Agent.Core",
                         "tests/PCLLF.WorldPreview.Tests", "tests/PCLLF.Agent.Tests",
                         "SchematicKit.Core", "PCLLF.WorldPreview.Core", "licenses", *[p for p in REQUIRED if "/" not in p]))
    paths.update(tracked(shared, "Shared", "LICENSE.txt"))
    selected = {}
    for name, mode in paths.items():
        path = Path(name)
        if OMIT.intersection(path.parts) or name.lower().endswith((".dll", ".exe", ".xaml", ".xaml.cs", ".ps1",
                                                                  ".dylib", ".class", ".pyc", ".vbproj")):
            continue
        if path.name in {"DefaultBackground.png", "DefaultBackgroundNight.png"}:
            raise ValueError("经典界面壁纸不属于 Mac 现代工作台的打包输入")
        if name.endswith(".csproj") and name not in projects:
            continue
        if not (name in required or
                name.startswith(("licenses/", resources + "/", "macOS/Core/", "macOS/Assistant/", "macOS/InstallChecks/",
                                 "macOS/Tests/", "macOS/App/", "macOS/PCLLF.SwiftUI.Core/", "macOS/Tools/")) or
                (name.endswith(".cs") and name.startswith(("PCLCS/", "PCLLF.MMCC.Core/", "PCLLF.Agent.Core/",
                                                          "SchematicKit.Core/", "PCLLF.WorldPreview.Core/", "MeloongCore/Shared/",
                                                          "tests/PCLLF.WorldPreview.Tests/", "tests/PCLLF.Agent.Tests/")))):
            continue
        file = ROOT / path
        if mode not in (0o100644, 0o100755) or not file.is_file() or file.resolve() != file:
            raise ValueError(f"缺少普通文件或存在符号链接 {name}")
        selected[name] = mode
    missing = required.difference(selected)
    if missing:
        raise ValueError("缺少已跟踪的构建输入，请检查暂存区\n" + "\n".join(sorted(missing)))
    return selected


def bundle(output):
    if output.suffix.lower() != ".zip":
        raise ValueError("输出文件应为 .zip")
    inputs = sources()
    if output.resolve() in (ROOT / path for path in inputs):
        raise ValueError("不能覆盖源码包输入文件")
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent) as scratch:
        stage = Path(scratch) / "source.zip"
        with zipfile.ZipFile(stage, "w") as archive:
            for name, mode in sorted(inputs.items()):
                # Fixed ZIP epoch and Git modes make mtime and umask irrelevant.
                info = zipfile.ZipInfo(PREFIX + name)
                info.create_system = 3
                info.external_attr = mode << 16
                archive.writestr(info, (ROOT / name).read_bytes(), zipfile.ZIP_DEFLATED, compresslevel=6)
        os.replace(stage, output)
    print(f"{output}  ({len(inputs)} 个文件)")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="从 Git 工作区生成独立的 macOS 源码 ZIP。请先暂存新增和移动的文件。")
    parser.add_argument("output", nargs="?", type=Path,
                        default=ROOT / "dist/macos/PCLLF-macos-support-source.zip")
    try:
        bundle(parser.parse_args().output.expanduser())
    except (ValueError, OSError, ET.ParseError, subprocess.CalledProcessError) as error:
        parser.error(str(error))
