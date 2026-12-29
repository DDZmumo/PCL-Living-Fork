#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Render the Mac sidebar path catalog as AppKit template images."""
import json
from pathlib import Path
import re
import sys

styles = {
    "evenodd": 'fill-rule="evenodd"',
    "nonzero": 'fill-rule="nonzero"',
    "outline": 'fill="none" stroke="black" stroke-width="2" stroke-linejoin="round" stroke-linecap="round"',
}


def render(name, icon):
    box, path = icon["viewBox"], icon["path"]
    if not re.fullmatch(r"[A-Za-z][A-Za-z0-9]*", name):
        raise ValueError(f"Invalid sidebar filename: {name}")
    if not re.fullmatch(r"-?\d+ -?\d+ [1-9]\d* [1-9]\d*", box):
        raise ValueError(f"Invalid viewBox for {name}")
    if not re.fullmatch(r"[A-Za-z0-9., \n+\-]+", path):
        raise ValueError(f"Invalid path for {name}")
    style = styles[icon["style"]]
    return f'<svg xmlns="http://www.w3.org/2000/svg" width="96" height="96" viewBox="{box}"><path {style} d="{path}"/></svg>'


if __name__ == "__main__":
    catalog = Path(__file__).resolve().parents[1] / "Resources" / "Sidebar.json"
    target = Path(sys.argv[1]) / "Sidebar"
    target.mkdir(parents=True, exist_ok=True)
    for name, icon in json.loads(catalog.read_text(encoding="utf-8")).items():
        (target / (name + ".svg")).write_text(render(name, icon), encoding="utf-8")
