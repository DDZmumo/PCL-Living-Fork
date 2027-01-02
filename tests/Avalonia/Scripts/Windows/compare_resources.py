#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Compare isolated WPF and Avalonia resource updates without network or user data."""
from pathlib import Path
import os
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[4]
WPF = ROOT / "tests/PCLLF.Native.Facade.Tests/bin/Release/net10.0-windows/PCLLF.Native.Facade.Tests.exe"
STEPS = ["Single", "Batch", "Cancel", "Corrupt", "NoSpace", "LockDuring", "FileInUse"]
ROW = re.compile(r"PACK-DISK (\w+) ([12](?: [0-9a-f]{64}){3})\b")


def run(command, env):
    result = subprocess.run(command, cwd=ROOT, env=env, capture_output=True, timeout=120,
                            encoding="utf-8", errors="replace")
    rows = ROW.findall(result.stdout)
    if result.returncode or [step for step, _ in rows] != STEPS:
        raise RuntimeError(f"Missing disk results ({result.returncode})\n"
                           f"{result.stdout[-3000:]}\n{result.stderr[-1800:]}")
    return dict(rows)


def main():
    if os.name != "nt":
        raise SystemExit("The paired disk check requires Windows and the Release builds of both test projects.")
    with tempfile.TemporaryDirectory(prefix="lf-pack-") as temp:
        env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("PCLLF_", "PCL_NATIVE_", "PCL_"))}
        env.update(PCL_NATIVE_REPOSITORY_ROOT=str(ROOT), PCLLF_PREVIEW_HOME=temp, PCLLF_GLASS_INTERACTIVE="0")
        wpf = run([str(WPF.resolve(strict=True)), "--groups", "resource-disk"], env)
        modern = run(["dotnet", "test", "tests/Avalonia/Backend", "-c", "Release", "--no-build",
                      "--filter", "FullyQualifiedName~ResourceDiskTests", "--logger", "console;verbosity=detailed"], env)
        for step in STEPS:
            if modern[step] != wpf[step]:
                raise RuntimeError(f"{step}: WPF {wpf[step]} vs Avalonia {modern[step]}")
            print("PASS WPF = Avalonia", step, wpf[step])


if __name__ == "__main__":
    main()
