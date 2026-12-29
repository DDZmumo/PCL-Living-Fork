#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Check the special edition's offline assets without Steam, FFmpeg or a Windows desktop."""
import hashlib
import io
import json
import re
import struct
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
ASSETS = ROOT / "modern/NeuroAssets"
SCENE = ROOT / "modern/Main/NeuroScene"
PRESETS = {
    # Runtime layer IDs used by FloatingScreenAssets and MachineLoveAssets.
    "3853784226": ("PackedComposition", "composition.jpg", "壁纸背景", {17, 108, 128, 129, 31, 37, 172}),
    "3523482736": ("PackedMachine", "machine-love.jpg", "合成 1", {16, 64, 94, 116}),
}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def relative(name):
    return not (":" in name or "\\" in name or {"", ".", ".."}.intersection(name.split("/")))


def manifest():
    # Exact case matters even on Windows. Display copies keep their original logical name.
    files = {}
    for folder in ("Content", "Display"):
        base = ASSETS / folder
        for path in base.rglob("*"):
            if path.is_file():
                name = path.relative_to(base).as_posix()
                require(path.resolve().is_relative_to(base.resolve()), f"External asset: {name}")
                require(folder == "Content" or name in files, f"Missing original for {name}")
                files[name] = path
    seen = set()
    for item in ET.parse(ASSETS / "Contents.props").iter("NeuroFile"):
        name = item.attrib["LogicalName"]
        require(relative(name) and not name.lower().endswith("-path.txt"), f"Unsafe resource name: {name}")
        require(name.casefold() not in seen, f"Duplicate resource: {name}")
        seen.add(name.casefold())
        path = files[name]
        require(item.attrib["Include"] == path.relative_to(ASSETS).as_posix(), f"Wrong source for {name}")
        # Content/** is -text in .gitattributes. Hash the same bytes as MSBuild.
        digest = hashlib.sha256(path.read_bytes()).hexdigest()
        require(digest == item.attrib["ExpectedSHA256"].lower(), f"SHA-256 mismatch: {name}")
    missing = [name for name in files if name.casefold() not in seen]
    require(not missing, f"Assets missing from Contents.props: {missing}")
    return files


def tracks(data, route=(b"moov", b"trak", b"mdia", b"hdlr")):
    """Read media handler types only. Ignore metadata handlers and encoded samples."""
    if not route:
        yield bytes(data[8:12])  # version/flags, pre_defined, handler_type
        return
    while data:
        size, kind = struct.unpack_from(">I4s", data)
        header = 8
        if size == 1:
            size, = struct.unpack_from(">Q", data, 8)
            header = 16
        elif size == 0:
            size = len(data)
        require(header <= size <= len(data), f"Invalid MP4 box: {kind}")
        if kind == route[0]:
            yield from tracks(data[header:size], route[1:])
        data = data[size:]


def check_scene(path, texture, layers):
    # PKGV0024 offsets are relative to the end of its directory.
    data = path.read_bytes()
    stream = io.BytesIO(data)

    def string():
        length, = struct.unpack("<I", stream.read(4))
        require(0 < length <= 1024, f"Invalid PKG string in {path}")
        return stream.read(length).decode("utf-8")

    require(string() == "PKGV0024", f"Invalid package: {path}")
    count, = struct.unpack("<I", stream.read(4))
    require(0 < count <= 1024, f"Invalid PKG entry count: {path}")
    index = {}
    for _ in range(count):
        name = string()
        require(relative(name) and name not in index, f"Unsafe or duplicate PKG entry: {name}")
        index[name] = struct.unpack("<II", stream.read(8))
    payload = memoryview(data)[stream.tell():]
    docs = {}
    for name, (offset, size) in index.items():
        require(size and offset + size <= len(payload), f"Invalid PKG bounds: {name}")
        if name.endswith(".json"):
            docs[name] = json.loads(payload[offset:offset + size].tobytes())
            require(not re.search(r'(?<!\w)[a-zA-Z]:[/\\]|file://', json.dumps(docs[name])),
                    f"Machine-specific path in {path.parent.name}/{name}")
    objects = docs["scene.json"]["objects"]
    require(layers <= {obj["id"] for obj in objects}, f"Missing runtime layers: {path}")
    for obj in objects:
        ref = obj.get("image") or obj.get("particle")
        require(ref in docs, f"Missing layer reference: {ref}")
    for name, material in docs.items():
        if name.startswith("materials/"):
            for shader in material["passes"]:
                for key in shader.get("textures", []):
                    require(f"materials/{key}.tex" in index, f"Missing texture: {key}")

    # Same 91-byte TEX header as Optimize-NeuroScenes.ps1. Inspect MP4 handlers, no decoder needed.
    offset, size = index[f"materials/{texture}.tex"]
    length, = struct.unpack_from("<I", payload, offset + 87)
    video = payload[offset + 91:offset + size]
    require(length == len(video) and video[4:8] == b"ftyp", f"Invalid video texture: {path}")
    require(list(tracks(video)) == [b"vide"], f"Expected one silent video: {path}")
    return len(data), hashlib.sha256(data).hexdigest()


def main():
    files = manifest()
    required = {"webwallgl.global.min.js", "WebWallGL-LICENSE.txt", "WebView2-LICENSE.txt", "WebView2-NOTICE.txt",
                "Companions/CREDITS.txt", "Postcards/CREDITS.txt", "Companions/neuron/shime1.png",
                "Companions/eviling/shime1.png"}
    require(required <= files.keys(), f"Missing bundled resources: {sorted(required - files.keys())}")
    credits = files["Postcards/CREDITS.txt"].read_text(encoding="utf-8-sig")
    cards = (SCENE / "NeuroPostcards.cs").read_text(encoding="utf-8-sig")
    gallery = re.findall(r'FromX\("[^"]+",\s*"([^"]+)",\s*"([^"]+)",\s*"(\d+)"\)', cards)
    require(gallery, "No credited gallery entries")
    for image, artist, post in gallery:
        require(f"Postcards/{image}" in files and f"https://x.com/{artist}/status/{post}" in credits,
                f"Missing gallery asset or credit: {image} (@{artist})")
    player = (SCENE / "NeuroScenePlayer.cs").read_text(encoding="utf-8-sig")
    for source in [SCENE.parent / "Glass/NeuroSceneOptions.cs", SCENE / "NeuroScenePlayer.cs",
                   SCENE / "bridge.js", SCENE / "index.html", ROOT / "scripts/Build-ModernRelease.ps1"]:
        require(not re.search(r"(?i)(?<!\w)[a-z]:[/\\][^\n]*?(?:steam|workshop|scene\.pkg)",
                              source.read_text(encoding="utf-8-sig")), f"Absolute Workshop dependency: {source}")
    for workshop, (constant, thumbnail, texture, layers) in PRESETS.items():
        require(f"Presets/{thumbnail}" in files, f"Missing thumbnail: {thumbnail}")
        size, digest = check_scene(files[f"Presets/{workshop}/scene.pkg"], texture, layers)
        require(re.search(rf'\b{constant}\s*=\s*"{digest}"', player, re.I) and str(size) in player,
                f"Update NeuroScenePlayer's packed hash and size for {workshop}")
    print(f"PASS Neuro assets: {len(files)} resources, {len(gallery)} credited postcards, both offline presets.")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, TypeError, struct.error, ET.ParseError) as error:
        sys.exit(f"FAIL Neuro assets: {error}")
