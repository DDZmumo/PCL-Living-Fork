#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Check the modern workbench dictionary and palette without a Windows runtime."""
from pathlib import Path
import re
import sys
from xml.etree import ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
GLASS = ROOT / "src/WPF/Modern/Main/Glass"
SHARED = ROOT / "src/Shared/Desktop/Features"
CONTROLS = SHARED / "Controls"
KEY = "{http://schemas.microsoft.com/winfx/2006/xaml}Key"
XAML = "{http://schemas.microsoft.com/winfx/2006/xaml/presentation}"

class DictionaryBuilder(ET.TreeBuilder):
    def doctype(self, name, pubid, system):
        raise ValueError("DTD declarations are not allowed in the workbench dictionary")


def read_dictionary(path: Path):
    # The dictionary comes from the checked-out PR. Reject DTDs before parsing
    # entity definitions and bound the input without installing CI dependencies.
    limit = 2 * 1024 * 1024
    with path.open("rb") as source:
        data = source.read(limit + 1)
    if len(data) > limit:
        raise ValueError("Workbench dictionary exceeds 2 MiB")
    parser = ET.XMLParser(target=DictionaryBuilder())
    parser.feed(data)
    return parser.close()


def check(folder: Path) -> list[str]:
    errors = []
    resources = {}
    controls = CONTROLS if folder == GLASS else folder
    for entry in read_dictionary(controls / "GlassPresentationResources.xaml"):
        key = entry.get(KEY)
        if not key:
            continue
        if key in resources:
            errors.append(f"Duplicate dictionary key: {key}")
        resources[key] = entry

    brushes = {key for key, node in resources.items()
               if key.startswith("GlassPresentation") and node.tag.endswith("Brush")}
    source = (controls / "GlassPageResources.cs").read_text(encoding="utf-8")
    # Each brush must have a detached default and both runtime paths, even when
    # the runtime swaps a solid brush for a gradient or a horizontal hover band.
    palette = source.split("internal void ApplyPalette()", 1)[-1]
    # The native high-contrast path returns before normal rendering.
    branch = re.search(r"if\s*\(SystemParameters.HighContrast\)\s*\{(.*?)\breturn;\s*\}", palette, re.S)
    if not branch:
        return ["Cannot locate the high-contrast branch in GlassPageResources.ApplyPalette"]
    contrast, normal = branch[1], palette[branch.end():]
    for mode, body in (("high contrast", contrast), ("normal", normal)):
        keys = set(re.findall(r'\bSet(?:Brush|Gradient|Band)\s*\(\s*"(GlassPresentation\w+)"', body))
        for key in sorted(brushes - keys):
            errors.append(f"{key}: missing {mode} brush")
        for key in sorted(keys - brushes):
            errors.append(f"{key}: missing dictionary default ({mode})")

    def setters(key):
        props, visited = {}, set()
        while key:
            if key in visited or key not in resources:
                errors.append(f"Missing or cyclic style base: {key}")
                break
            visited.add(key)
            element = resources[key]
            for setter in element.findall(XAML + "Setter"):
                props.setdefault(setter.get("Property"), setter.get("Value"))
            parent = element.get("BasedOn")
            if not parent:
                break
            match = re.fullmatch(r"\{StaticResource\s+([^}]+)\}", parent)
            if not match:
                errors.append(f"{key}: cannot resolve BasedOn {parent}")
                break
            key = match[1]
        return props

    for name in ("GlassControlHeight", "GlassSearchHeight", "GlassCompactHeight", "GlassInlineHeight",
                 "GlassControlRadius", "GlassPresentationFocus", "GlassSettingHeadingMargin", "GlassSettingGroupMargin"):
        if name not in resources:
            errors.append(f"Missing shared resource: {name}")

    for key, node in resources.items():
        if node.tag != XAML + "Style" or node.get("TargetType") not in ("Button", "ButtonBase"):
            continue
        props = setters(key)
        if props.get("FocusVisualStyle") != "{StaticResource GlassPresentationFocus}":
            errors.append(f"{key}: missing shared focus indicator")
        if props.get("motion:PressFeedback.IsEnabled", "").lower() != "true":
            errors.append(f"{key}: missing press feedback")

    for key in ("GlassCommand", "GlassPrimaryCommand", "GlassDangerCommand", "GlassCautionCommand",
                "GlassPresentationTextBox", "GlassPresentationPasswordBox", "GlassPresentationComboBox",
                "GlassPresentationSearchBox", "GlassInlineTextBox"):
        expected = {"GlassPresentationSearchBox": "GlassSearchHeight",
                    "GlassInlineTextBox": "GlassInlineHeight"}.get(key, "GlassControlHeight")
        if setters(key).get("MinHeight") != "{StaticResource " + expected + "}":
            errors.append(f"{key}: MinHeight must use {expected}")

    for key in ("GlassPresentationTextBox", "GlassPresentationPasswordBox"):
        if key in resources and resources[key].get("BasedOn") != "{StaticResource GlassPresentationInput}":
            errors.append(f"{key}: use the shared input template")

    for style in ("GlassCircleCommand", "GlassSubtleCircleCommand", "GlassPrimaryCircleCommand",
                  "GlassSegmentCommand", "GlassChoiceTile"):
        if style not in resources:
            errors.append(f"Missing shared style: {style}")

    folders = (folder, SHARED, ROOT / "src/Shared/Desktop/Main/Glass") if folder == GLASS else (folder,)
    for page in sorted(page for base in folders for page in base.rglob("*.cs")):
        code = page.read_text(encoding="utf-8-sig")
        for match in re.finditer(r'\bForegroundProperty\s*,[^;]*?"GlassPresentationDanger"', code):
            line = code.count("\n", 0, match.start()) + 1
            errors.append(f"{page.name}:{line}: use GlassPresentationDangerText for danger labels")
        if page.name != "GlassSearchField.cs" and '"GlassPresentationSearchBox"' in code:
            errors.append(f"{page.name}: use GlassSearchField for search controls")
        for match in re.finditer(r'new Button\s*\{\s*Content\s*=\s*"[^"\n]*"\s*,\s*Style\s*=\s*'
                                 r'[\w.]+\("GlassPresentation(?:Accent)?Button"\)', code):
            line = code.count("\n", 0, match.start()) + 1
            errors.append(f"{page.name}:{line}: use GlassControls.Command for a plain text button")
    return errors


if __name__ == "__main__":
    issues = check(GLASS)
    if issues:
        sys.exit("\n".join(issues))
    print("PASS modern control styles, heights and palette coverage")
