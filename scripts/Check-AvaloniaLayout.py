# SPDX-License-Identifier: MPL-2.0
"""Check the preview graph without loading a host or restoring NuGet packages."""
from pathlib import Path
import re
import xml.etree.ElementTree as ET

repo = Path(__file__).resolve().parents[1]
ava = repo / "src/Avalonia"
tests = repo / "tests/Avalonia"
hosts = {ava / name for name in ("Linux", "MacOS", "Windows")}
common = {ava / name for name in ("Modern", "Shared", "Backend", "Platform")}
headless = {ava / "Backend", ava / "Platform"}
expected = hosts | common | {tests / "Backend", tests / "Windows"}


def resolve(folder, value):
    if "$(" in value:
        raise ValueError(f"Evaluate the dynamic reference with MSBuild: {value}")
    result = (folder / value.replace("\\", "/")).resolve(strict=True)
    # A casing mismatch on Windows also breaks a clean Linux checkout.
    if result.name not in {p.name for p in result.parent.iterdir()}:
        raise ValueError(f"Incorrect filename case: {value}")
    return result


nodes = [resolve(ava, item.attrib["Path"])
         for item in ET.parse(ava / "PCLLF.Avalonia.slnx").iter("Project")]
if len(nodes) != len(expected) or {p.parent for p in nodes} != expected:
    raise ValueError(f"Unexpected solution layout: {nodes}")

graph = {}
for project in nodes:
    tree = ET.parse(project)
    refs = [resolve(project.parent, ref.attrib["Include"]) for ref in tree.iter("ProjectReference")]
    if len(refs) != len(set(refs)):
        raise ValueError(f"Duplicate reference in {project}")
    graph[project] = refs
    if project.parent in common | hosts:
        for item in tree.iter("Compile"):
            for name in item.get("Include", "").split(";"):
                if not name or "*" in name:
                    continue
                path = resolve(project.parent, name)
                if any(path.is_relative_to(host) and project.parent != host for host in hosts):
                    raise ValueError(f"{project} compiles host source {path}")
    if project.parent in headless:
        for item in tree.iter("PackageReference"):
            if item.attrib["Include"].startswith("Avalonia"):
                raise ValueError(f"UI dependency in {project}")


def visit(project, chain):
    if project in chain:
        raise ValueError(f"Cyclic dependency: {chain + [project]}")
    for ref in graph.get(project, ()):
        if project.parent in common | hosts and ref.parent in hosts:
            raise ValueError(f"{project} depends on host {ref}")
        if project.parent in headless and ref.parent in common - headless:
            raise ValueError(f"UI reference in {project}: {ref}")
        visit(ref, chain + [project])


for node in nodes:
    visit(node, [])

# A stale wildcard succeeds at build time but silently drops the bundled fonts.
modern = ava / "Modern"
ui = ET.parse(modern / "PCLLF.Avalonia.Modern.csproj")
fonts = {font for item in ui.iter("AvaloniaResource")
         for pattern in item.attrib["Include"].split(";") if pattern.endswith("*.ttf")
         for font in modern.glob(pattern)}
if len(fonts) != 3 or fonts != set((modern / "Assets/Fonts").glob("*.ttf")):
    raise ValueError(f"Expected the three bundled font faces, found {fonts}")
prefix = "avares://PCLLF.Avalonia.Modern/Themes/"
themes = {entry.attrib["Source"] for entry in ET.parse(modern / "App.axaml").iter()
          if entry.tag.endswith("}StyleInclude")}
if len(themes) != 6 or themes != {prefix + p.name for p in (modern / "Themes").glob("*.axaml")}:
    raise ValueError(f"Check theme URIs: {themes}")
# Assets keep their logical Link even when the referring AXAML file moves to a subfolder.
linked = set()
for item in ui.iter("AvaloniaResource"):
    if "Link" not in item.attrib:
        continue
    for pattern in item.attrib["Include"].split(";"):
        for asset in modern.glob(pattern):
            linked.add(item.attrib["Link"].replace("%(Filename)", asset.stem).replace("%(Extension)", asset.suffix))
for view in modern.rglob("*.axaml"):
    if {"obj", "bin"}.intersection(view.parts):
        continue
    for uri in re.findall(r'avares://PCLLF[.]Avalonia[.]Modern/([^"\s]+)', view.read_text(encoding="utf-8-sig")):
        if not uri.endswith(".axaml") and uri not in linked:
            raise ValueError(f"Missing linked Avalonia asset in {view}: {uri}")
print(f"PASS Avalonia layout: {len(nodes)} projects, {sum(map(len, graph.values()))} direct references.")
