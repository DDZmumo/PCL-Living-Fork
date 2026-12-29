#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Create Finder's per-volume layout without controlling the user's Finder."""
import os
from pathlib import Path
import plistlib
import sys
from ds_store import DSStore
from mac_alias import Alias

# Finder may resolve a background alias against an already-mounted older
# installer with the same volume name, even if their creation dates differ.
with Path(__file__).resolve().parents[1].joinpath("Info.plist").open("rb") as info:
    app = plistlib.load(info)
VOLUME = f"{app['CFBundleName']} {app['CFBundleShortVersionString']}"
BACKGROUND = ".background/Install.tiff"
POSITIONS = {"PCLLF.app": (104, 138), "Applications": (504, 138)}
WINDOW = "{{160, 140}, {608, 280}}"

def check(condition, reason):
    if not condition:
        raise RuntimeError(reason)

def volume_names():
    yield VOLUME
    # A v2 Finder alias has a 27-byte legacy volume name field.
    for serial in range(2, 1000):
        yield f"{VOLUME} ({serial})"

def available_volume(parent=Path("/Volumes")):
    for name in volume_names():
        if len(name.encode()) <= 27 and not os.path.lexists(parent / name):
            return name
    raise RuntimeError("No available PCLLF installer volume name")

def mounted_name(alias):
    # Use the actual volume throughout create and verify. Choosing again on
    # remount would be sensitive to unrelated Finder mount/unmount events.
    name = os.fsdecode(alias.volume.name)
    check(name in volume_names(), "unexpected disk image name")
    return name

def write(root):
    background = root / BACKGROUND
    alias = Alias.for_file(str(background))
    # The build uses a temporary mount point. Finder should resolve the
    # original HFS+ catalog ID, with the ordinary volume name as fallback.
    alias.volume.posix_path = ("/Volumes/" + mounted_name(alias)).encode()
    window = {
        "WindowBounds": WINDOW, "ShowToolbar": False, "ShowStatusBar": False,
        "ShowTabView": False, "ShowPathbar": False, "ShowSidebar": False,
        "ContainerShowSidebar": False, "PreviewPaneVisibility": False,
        "SidebarWidth": 0,
    }
    view = {
        "viewOptionsVersion": 1, "arrangeBy": "none", "showIconPreview": True,
        "showItemInfo": False, "labelOnBottom": True, "textSize": 15.0,
        "iconSize": 108.0, "backgroundType": 2, "backgroundImageAlias": alias.to_bytes(),
        "gridOffsetX": 0.0, "gridOffsetY": 0.0, "gridSpacing": 100.0,
        "scrollPositionX": 0.0, "scrollPositionY": 0.0,
        "backgroundColorRed": 0.932, "backgroundColorGreen": 0.93, "backgroundColorBlue": 0.93,
    }
    with DSStore.open(str(root / ".DS_Store"), "w+") as db:
        db["."]["vSrn"] = ("long", 1)
        db["."]["bwsp"] = window
        db["."]["icvl"] = ("type", b"icnv")
        db["."]["icvp"] = view
        for title, xy in POSITIONS.items():
            db[title]["Iloc"] = xy

def verify(root, alias_out=None):
    visible = {p.name for p in root.iterdir() if not p.name.startswith(".")}
    check(visible == set(POSITIONS), "unexpected visible item(s) in DMG")
    check(os.readlink(root / "Applications") == "/Applications", "wrong Applications target")
    check((root / "PCLLF.app/Contents/MacOS/PCLLF").is_file(), "missing app")
    with DSStore.open(str(root / ".DS_Store"), "r") as db:
        check(db["."]["icvl"] == (b"type", b"icnv"), "icon view missing")
        window = db["."]["bwsp"]
        check(window["WindowBounds"] == WINDOW and not window["ShowToolbar"], "bad window layout")
        opts = db["."]["icvp"]
        check(opts["arrangeBy"] == "none" and opts["iconSize"] == 108.0, "bad icon layout")
        for title, xy in POSITIONS.items():
            check(tuple(db[title]["Iloc"]) == xy, "bad position for " + title)
        alias = Alias.from_bytes(opts["backgroundImageAlias"])
        actual = mounted_name(Alias.for_file(str(root / BACKGROUND)))
        check(alias.volume.name == actual and alias.volume.posix_path == "/Volumes/" + actual, "bad volume alias")
        check(alias.target.posix_path == "/" + BACKGROUND, "bad background path")
        check(alias.target.cnid == (root / BACKGROUND).stat().st_ino, "broken background reference")
        if alias_out is not None:
            with Path(alias_out).open("xb") as saved:
                saved.write(opts["backgroundImageAlias"])
    print("Validated Finder layout:", WINDOW, POSITIONS, "background alias OK")

if __name__ == "__main__":
    if sys.argv[1:] == ["volume-name"]:
        print(available_volume())
        sys.exit(0)
    operation, mountpoint, *destination = sys.argv[1:]
    check(len(destination) <= 1, "expected at most one alias destination")
    root = Path(mountpoint).resolve()
    check(root.is_mount() and root != Path("/"), "expected mounted disk image")
    if operation == "create":
        write(root)
    elif operation != "verify":
        raise ValueError(operation)
    verify(root, *destination)
