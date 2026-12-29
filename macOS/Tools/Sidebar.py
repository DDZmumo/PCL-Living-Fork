#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Bundle the actual WPF sidebar geometry as AppKit template images."""
from pathlib import Path
import re
import sys

root = Path(__file__).resolve().parents[2]
main = root / "modern/Main"
glass = main / "Glass"
target = Path(sys.argv[1]) / "Sidebar"
target.mkdir(parents=True, exist_ok=True)


def write(name, geometry, view_box, outline=False):
    rule = "nonzero" if geometry.startswith("F1 ") else "evenodd"
    path = re.sub(r"^F[01]\s+", "", geometry)
    if not re.fullmatch(r"[A-Za-z0-9., \n+\-]+", path):
        raise ValueError(f"Unsupported WPF geometry in {name}")
    style = 'fill="none" stroke="black" stroke-width="2" stroke-linejoin="round" stroke-linecap="round"' if outline else f'fill-rule="{rule}"'
    box = f"0 0 {view_box} {view_box}" if isinstance(view_box, int) else view_box
    svg = f'<svg xmlns="http://www.w3.org/2000/svg" width="96" height="96" viewBox="{box}"><path {style} d="{path}"/></svg>'
    (target / (name + ".svg")).write_text(svg, encoding="utf-8")


def constant(file, key, name, size):
    source = file.read_text(encoding="utf-8-sig")
    item = re.search(r'\bconst string ' + key + r'\s*=\s*"([^"]+)"', source)
    if not item:
        raise ValueError(f"Missing {key} in {file}")
    write(name, item.group(1), size)


for item, box in {"Launch":"36 35 128 130", "Download":1024, "Links":24,
                  "Personalization":1128,"System":1024,"Help":1024,
                  "About":1024,"Logs":"0 0 16 16","Toolbox":"0 0 16 18"}.items():
    constant(glass / "GlassSidebarIcons.cs", item, item, box)

constant(glass / "GlassJavaGraphics.cs", "Icon", "Java", 24)
constant(main / "Modules/Base/ModBase.cs", "IconButtonPersonalSettings", "Sync", 24)
for item in ["Setup", "Save", "List", "Open", "Refresh", "User"]:
    constant(root / "PCLCS/Foundation/LegacyBaseIcons.cs", "IconButton" + item, item, 1024)
constant(glass / "InstanceSidebarIcons.cs", "Copy", "Copy", 24)
keyboard = (glass / "InstanceSidebarIcons.cs").read_text().split("Keyboard = Outline(", 1)[1].split(");", 1)[0]
write("Keyboard", " ".join(re.findall(r'"([^"]+)"', keyboard)), 24, True)

catalog = main / "Application/ResourceBrowserCatalog.cs"
constant(catalog, "InstallIcon", "Install", "-50 0 804 804")
for entry in ["Mod","Pack","DataPack","Map","ResourcePack","Shader"]:
    line = next(line for line in catalog.read_text().splitlines() if "new(SubPage.Download" + entry + "," in line)
    write(entry, re.findall(r'"([^"]+)"', line)[-1], 24 if entry == "Map" else 1024)
