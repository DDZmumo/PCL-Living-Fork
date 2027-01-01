#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Negative controls for Check-SharedArchitecture, including real compiled API leaks."""
import argparse
from pathlib import Path
import runpy

CHECK = runpy.run_path(str(Path(__file__).resolve().parents[1] / "Check-SharedArchitecture.py"))


def reject(message, function, *args):
    try:
        function(*args)
    except ValueError as error:
        if message in str(error):
            return
        raise
    raise AssertionError(f"Did not reject {message}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--inspector", type=Path)
    args = parser.parse_args()
    tool = args.inspector or CHECK["build_tool"]("scripts/shared-architecture/SharedArchitecture.csproj", "Release")
    fixture = CHECK["build_tool"]("scripts/tests/shared-architecture/negative/InvalidContracts.csproj", "Release")
    row, = CHECK["inspect"](tool, "shared", [fixture])
    for name in ("WindowsBase", "System.Windows.Forms", "Microsoft.WindowsDesktop.App.WPF", "Avalonia.Controls",
                 "Main", "PCLLF.Modern", "PCLLF.Classic", "PCLLF.Presentation", "MeloongCore.Wpf", "LivingPCL"):
        reject("desktop dependency", CHECK["dependency"], name + ".dll", "PCLCS")
    reject("platform dependency", CHECK["dependency"], "PCLLF.Platform.Windows", "Agent")
    for name in ("PCLCS", "System.Drawing.Primitives", "SchematicKit.Core", "PCLLF.WorldPreview.Core"):
        CHECK["dependency"](name, "positive")
    props = dict(AssemblyName="PCLCS", OutputType="Library", TargetFramework="net10.0", TargetFrameworks="",
                 TargetPlatformIdentifier="", UseWPF="", UseWindowsForms="")
    items = {key: [] for key in ("Reference", "ReferencePath", "ProjectReference", "PackageReference",
                                 "FrameworkReference", "InternalsVisibleTo")}
    facade = {"Identity": "WindowsBase.dll", "FrameworkReferenceName": "Microsoft.NETCore.App"}
    CHECK["check_project"]("PCLCS", props, dict(items, Reference=[facade]))
    explicit = {"Identity": "WindowsBase", "Aliases": "unusedUi"}
    reject("WindowsBase", CHECK["check_project"], "PCLCS", props, dict(items, Reference=[facade, explicit]))
    reject("must target", CHECK["check_project"], "PCLCS", dict(props, TargetFramework="net10.0-windows"), items)
    reject("UseWPF", CHECK["check_project"], "PCLCS", dict(props, UseWPF="true"), items)
    ui = {"FullPath": str(CHECK["ROOT"] / "src/WPF/Modern/Main/PCL-Living-Fork.Modern.csproj"), "Aliases": "hidden"}
    reject("disallowed project", CHECK["check_project"], "PCLCS", props, dict(items, ProjectReference=[ui]))
    reject("friend access", CHECK["check_project"], "PCLCS", props, dict(items, InternalsVisibleTo=[{"Identity": "Main"}]))
    for key in ("runtime", "runtimeTargets", "compile", "dependencies", "frameworkReferences"):
        edge = {"libraries": {}, "targets": {"net10.0": {"SilentAdapter/1": {key: {"lib/Avalonia.Base.dll": {}}}}}}
        reject("SilentAdapter", CHECK["graph"], edge, "PCLCS")
    empty = dict(PublicApi=[], Types=[], TypeReferences=[], Members=[], ShellLiterals=[])
    # Check each metadata surface independently. A TypeDef hit must not mask a broken signature decoder.
    for token in ("::get_Read", "::Open", "::get_Schedule"):
        signatures = [s for s in row["PublicApi"] if token in s]
        reject("UI scheduler" if token == "::get_Schedule" else "UI type",
               CHECK["check_api"], "PCLCS", dict(empty, PublicApi=signatures))
    reject("synchronization context", CHECK["check_api"], "PCLCS", dict(empty, Members=row["Members"]))
    source = "/_/src/Shared/Platform/Windows/WindowsShell.cs"
    for marker in ("pack://application:,,,/PCLLF.Classic;component/Views/Page.xaml", source):
        if marker not in row["ShellLiterals"]:
            raise AssertionError(f"Inspector missed {marker}")
        reject("desktop binding", CHECK["check_api"], "PCLCS", dict(empty, ShellLiterals=[marker]))
    for marker in (source.replace("/", '\\'), "PCLLF.Platform.Windows"):
        reject("desktop binding", CHECK["check_api"], "PCLCS", dict(empty, ShellLiterals=[marker]))
    windows = dict(empty, Sources={source: "checksum"}, ShellLiterals=[source, source.replace("/", '\\')])
    CHECK["check_api"](CHECK["WINDOWS"], windows)
    reject("desktop binding", CHECK["check_api"], "PCLCS", windows)
    reject("desktop binding", CHECK["check_api"], CHECK["WINDOWS"], dict(windows, ShellLiterals=[source + ".dll"]))
    reject("desktop binding", CHECK["check_api"], CHECK["WINDOWS"], dict(windows, ShellLiterals=["PCLLF.Modern"]))
    reject("stale", CHECK["check_sources"], "PCLCS", {"/_/src/Core/PCLLF.Core/Source/Service.cs": "wrong"}, {"src/Core/PCLLF.Core/Source/Service.cs": "correct"})
    print("PASS shared architecture controls for targets, reverse edges, compiled API, scheduler, pack URI and PDB drift")


if __name__ == "__main__":
    main()
