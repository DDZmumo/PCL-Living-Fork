#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Build a separate Windows comparison bundle. The normal packages remain ModernOnly."""
import argparse
import os
from pathlib import Path
import subprocess
import tempfile

from package import ROOT, OUT, verify


def test_switching():
    """Exercise the optional Windows host without opening a user's launcher profile."""
    if os.name != "nt" or not (Path(os.environ.get("JAVA_HOME", "")) / "bin/javac.exe").is_file():
        raise SystemExit("Run on an interactive Windows desktop with JAVA_HOME set to JDK 21.")
    tests = ROOT.parent / "tests"
    host = tests / "PCLLF.WpfHost.Tests"
    facade = tests / "PCLLF.Native.Facade.Tests"
    desktop = ROOT / "Tests.Desktop"
    env = os.environ.copy()
    env.pop("PCLLF_PREVIEW_SHELL", None)

    def run(*args):
        subprocess.run(args, cwd=ROOT.parent, env=env, check=True)

    for project in (host, facade, desktop):
        run("dotnet", "build", project, "-c", "Release", "-v:q")
    peer = host / "bin/Release/net10.0-windows/PCLLF.WpfHost.Tests.exe"
    run(peer)
    run(facade / "bin/Release/net10.0-windows/PCLLF.Native.Facade.Tests.exe", "--groups", "shell-preview")
    run("dotnet", "run", "--project", desktop, "-c", "Release", "--no-build", "--", "--workbench-switch", peer)


def publish(project, target, *options):
    subprocess.run(["dotnet", "publish", str(project), "-r", "win-x64", "-c", "Release",
                    "--self-contained", "false", "-p:WorkbenchPreview=true", "-p:PublishTrimmed=false",
                    "-p:DebugType=None", "-o", str(target), *options], check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--output", type=Path, default=OUT / "WindowsWorkbenchPreview")
    mode.add_argument("--test", action="store_true", help="Run isolated WPF and Avalonia window tests without packaging")
    args = parser.parse_args()
    if args.test:
        test_switching()
        return
    target = args.output.resolve()
    if target.exists():
        parser.error(f"{target} already exists. Choose a fresh directory with --output.")
    target.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=target.parent) as temp:
        bundle = Path(temp) / "preview"
        publish(ROOT / "Desktop.Windows", bundle)
        verify(bundle, "win-x64")
        companion = bundle / "Wpf"
        publish(ROOT.parent / "desktop/Host/PCLLF.WpfHost.csproj", companion, "-p:ShellFlavor=Both")
        for name in ("LivingPCL.exe", "LivingPCL.dll", "LivingPCL.runtimeconfig.json", "LivingPCL.deps.json",
                     "PCLLF.Classic.dll", "PCLLF.Modern.dll", "PCLLF.Wpf.Shared.dll"):
            if not (companion / name).is_file():
                raise FileNotFoundError(companion / name)
        bundle.rename(target)
    print("Windows preview ready", target / "PCLLF.Desktop.Windows.exe")


if __name__ == "__main__":
    main()
