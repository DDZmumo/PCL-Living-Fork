#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Run only two fixture-owned workbenches, in alternating order on the same desktop."""
import argparse
import json
import math
import os
from pathlib import Path
import statistics
import subprocess

REPO = Path(__file__).resolve().parents[4]
PREFIX = "PCLLF_SAMPLE "
NAV = ["system", "appearance", "download", "experiments"] * 3
STAGES = ["ready", "arrived", "idle", *NAV, "settled", "idleAfterNavigation", "minimized", "restore", "resumed"]


def run(host, target):
    command = [str(target.resolve(strict=True))]
    if host == "WPF":
        command.extend(["--groups", "glass-window"])
    # Do not inherit other opt-in capture, soak or launcher switches.
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("PCLLF_", "PCL_NATIVE_"))}
    env.update(PCLLF_WINDOW_SAMPLE="1", PCL_NATIVE_REPOSITORY_ROOT=str(REPO))
    result = subprocess.run(command, cwd=target.parent, env=env, capture_output=True, timeout=100,
                            encoding="utf-8", errors="replace")
    payloads = [line[len(PREFIX):] for line in result.stdout.splitlines() if line.startswith(PREFIX)]
    if result.returncode or len(payloads) != 1:
        raise RuntimeError(f"{host} fixture failed ({result.returncode})\n{result.stdout[-1500:]}\n{result.stderr[-1800:]}")
    sample = json.loads(payloads[0])
    rows = sample["rows"]
    if sample["host"] != host or [r["Stage"] for r in rows] != STAGES or any(
            r["DurationMs"] <= 0 or r["PrivateBytes"] <= 0 or r["WorkingSetBytes"] <= 0 or
            r["Stage"] in NAV and not r["CallbackMs"] for r in rows):
        raise ValueError(f"{host} returned incomplete samples")
    return sample


def summarize(sample):
    rows = sample["rows"]
    def stage(name):
        return next(r for r in rows if r["Stage"] == name)

    idle = stage("idle")
    pages = [r for r in rows if r["Stage"] in NAV]
    intervals = sorted(t for row in pages for t in row["CallbackMs"][1:])
    if not intervals:
        raise ValueError("Missing animation callbacks")
    return dict(readyMs=rows[0]["EndMs"], processReadyMs=sample["processReadyMs"],
                idlePrivateMiB=idle["PrivateBytes"] / 1048576,
                idleWorkingSetMiB=idle["WorkingSetBytes"] / 1048576,
                idleCpuPct=idle["CpuMs"] * 100 / idle["DurationMs"],
                navigationCpuMs=sum(row["CpuMs"] for row in pages),
                navigationAllocatedMiB=sum(row["AllocatedBytes"] for row in pages) / 1048576,
                firstCallbackMedianMs=statistics.median(row["CallbackMs"][0] for row in pages),
                frameMedianMs=statistics.median(intervals), frameP95Ms=intervals[math.ceil(len(intervals) * .95) - 1],
                settledMiB=stage("settled")["PrivateBytes"] / 1048576,
                postIdlePrivateMiB=stage("idleAfterNavigation")["PrivateBytes"] / 1048576,
                restoreMs=rows[-2]["CallbackMs"][0], resumedPrivateMiB=rows[-1]["PrivateBytes"] / 1048576)


def compare(samples):
    for name in ("os", "scale", "width", "height", "cores"):
        values = {s[name] for s in samples}
        if len(values) != 1:
            raise ValueError(f"Mismatched {name}: {values}. Keep the raw samples separate.")
    metrics = [(sample["host"], sample["trial"], summarize(sample)) for sample in samples]
    for host in ("WPF", "Avalonia"):
        for kind, indexes in (("first", [1]), ("repeat", range(2, len(samples) + 1))):
            measured = [row for app, i, row in metrics if app == host and i in indexes]
            if not measured:
                continue
            result = {key: [round(f(values), 2) for f in (min, statistics.median, max)]
                      for key in measured[0] for values in [[m[key] for m in measured]]}
            print(host, kind, len(measured), "min/median/max", json.dumps(result), flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--wpf", type=Path, default=REPO / "tests/PCLLF.Native.Facade.Tests/bin/Release/net10.0-windows/PCLLF.Native.Facade.Tests.exe")
    parser.add_argument("--avalonia", type=Path, default=REPO / "tests/Avalonia/Windows/bin/Release/net10.0/PCLLF.Desktop.Tests.exe")
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--trials", type=int, default=3)
    parser.add_argument("--report-only", action="store_true")
    args = parser.parse_args()
    if args.report_only:
        compare(json.loads(args.output.read_text(encoding="utf-8")))
        return
    if os.name != "nt" or not 1 <= args.trials <= 20:
        parser.error("Requires an isolated Windows desktop, JDK 21 and 1..20 trials")
    if args.output.exists():
        parser.error("Select a new output file to retain earlier samples")
    order = [("WPF", args.wpf), ("Avalonia", args.avalonia)]
    args.output.parent.mkdir(parents=True, exist_ok=True)
    samples = []
    for trial in range(1, args.trials + 1):
        for host, path in order:
            print("Measuring", host, trial, flush=True)
            sample = run(host, path)
            sample.update(trial=trial, bundledRuntime=(path.parent / "coreclr.dll").is_file())
            samples.append(sample)
            args.output.write_text(json.dumps(samples, indent=2) + "\n", encoding="utf-8")
        order.reverse()
    compare(samples)


if __name__ == "__main__":
    main()
