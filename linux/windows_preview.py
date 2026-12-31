#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Build a separate Windows comparison bundle. The normal packages remain ModernOnly."""
import argparse
from pathlib import Path
import subprocess
import tempfile

from package import ROOT, OUT, verify


def publish(project, target, *options):
    subprocess.run(["dotnet", "publish", str(project), "-r", "win-x64", "-c", "Release",
                    "--self-contained", "false", "-p:WorkbenchPreview=true", "-p:PublishTrimmed=false",
                    "-p:DebugType=None", "-o", str(target), *options], check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=OUT / "WindowsWorkbenchPreview")
    target = parser.parse_args().output.resolve()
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
