# SPDX-License-Identifier: MPL-2.0
# This Source Code Form is subject to the terms of the Mozilla Public License,
# v. 2.0. If a copy of the MPL was not distributed with this file, You can obtain
# one at https://mozilla.org/MPL/2.0/.
"""Verify scope/notice files and optional published dependency coverage."""
import argparse
import importlib.util
import json
from pathlib import Path


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--deps", type=Path)
    args = parser.parse_args()
    root = Path(__file__).resolve().parents[1]
    manifest = json.loads((root / "licenses/manifest.json").read_text(encoding="utf-8"))
    covered = (root / manifest["originalSourceList"]).read_text(encoding="utf-8").splitlines()
    assert len(set(covered)) == len(covered), "Duplicate original-source entries"
    for name in covered:
        file = (root / name).resolve()
        assert file.is_relative_to(root), "Source path leaves workspace"
        assert not name.startswith(("MeloongCore/", "Windows/modern/Presentation/NativeWpf/", "Windows/presentation/Controls/")), "Third-party/inherited source in MPL scope"
        assert "SPDX-License-Identifier: MPL-2.0" in file.read_text(encoding="utf-8-sig")[:700], "Missing MPL notice: " + name
    assert "Mozilla Public License Version 2.0" in (root / manifest["originalLicenseText"]).read_text(encoding="utf-8"), "Missing MPL text"
    for component in manifest["components"]:
        assert component["source"], "Missing component source"
        for name in component["texts"]:
            file = (root / name).resolve()
            assert file.is_relative_to(root) and file.is_file() and file.stat().st_size > 50, "Missing license: " + name
    spec = importlib.util.spec_from_file_location("license_notices_builder", root / "scripts/Build-LicenseNotices.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    index, offline = module.render(root)
    assert (root / "THIRD-PARTY-NOTICES.md").read_text(encoding="utf-8") == index, "Regenerate third-party index"
    assert (root / "licenses/THIRD-PARTY-NOTICES.txt").read_text(encoding="utf-8") == offline, "Regenerate offline notices"
    windows = root / "Windows/modern/Main/PCL-Living-Fork.Modern.csproj"
    if windows.is_file():
        assert "Licenses/ThirdParty.txt" in windows.read_text(encoding="utf-8-sig"), "Windows offline notices are not embedded"
    packaging = (root / "macOS/build.sh").read_text(encoding="utf-8")
    assert "THIRD-PARTY-NOTICES.md" in packaging and 'cp -R ../licenses "$res/Legal/"' in packaging, "Mac notices are not packaged"
    legal = root / "macOS/Resources/Legal/ThirdParty"
    apache = (legal / "Apache-2.0.txt").read_text(encoding="utf-8").strip()
    lwjgl = (root / "licenses/texts/LWJGL-Unsafe-Agent-Apache-2.0.txt").read_text(encoding="utf-8").strip()
    assert apache == lwjgl, "Missing or altered Mac Apache license"
    assert "../Apache-2.0.txt" in (legal / "LwjglUnsafeAgent/NOTICE.txt").read_text(encoding="utf-8"), "LWJGL notice link"
    assert not any(p.suffix.lower() in (".ps1", ".java", ".cs", ".xaml", ".csproj", ".gradle") for p in legal.rglob("*")), "Windows sources in Mac notices"
    for item in ("HMCLTransformerDiscoveryService", "Markdig", "MeloongCore-Wpf"):
        assert not (legal / item).exists(), "Windows-only notice directory in Mac package: " + item
    for item in manifest["unresolved"]:
        for name in item.get("files", []):
            assert (root / name).exists(), "Missing provenance path: " + name
    if args.deps:
        deps = json.loads(args.deps.read_text(encoding="utf-8-sig"))
        names = {item["id"] for item in manifest["components"]}
        names.update(name for item in manifest["components"] for name in item.get("runtimeNames", []))
        own = {"LivingPCL", "PCLCS", "PCLCS.Reference", "PCLLF.WPF.Core", "PCLLF.WPF.Core.Reference", "PCLLF.Presentation", "PCLLF.Presentation.Reference"}
        own.update({"WorkbenchCore", "SchematicKit.Core"})
        own.update({"PCLLF.WorldPreview.Core", "PCLLF.WorldPreview.Wpf", "SchematicKit"})
        own.update({"PCLLF.Classic", "PCLLF.Classic.Presentation", "PCLLF.Classic.WPF.Core"})
        missing = {name.rsplit("/", 1)[0] for name in deps["libraries"]} - names - own
        assert not missing, "Runtime dependencies absent from notices: " + ", ".join(sorted(missing))
    print(f"PASS licenses: {len(covered)} MPL source files, {len(manifest['components'])} components, embedded offline texts in sync.")
    print(f"OPEN evidence items: {len(manifest['unresolved'])}; see docs/licensing-audit.md.")


if __name__ == "__main__":
    main()
