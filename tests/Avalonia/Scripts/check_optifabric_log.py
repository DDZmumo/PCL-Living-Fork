#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Reduce one local game log / HotSpot thread print to non-identifying remapping evidence."""
import argparse
import json
import re
from pathlib import Path


def cycle(threads):
    """Match the same monitor in a single snapshot. An unrelated BLOCKED thread isn't evidence."""
    for main in threads:
        if not all(frame in main for frame in ("CompletableFuture.join(", "tinyremapper.TinyRemapper.apply(",
                                                "OptifineSetup.remapOptifine(")):
            continue
        for monitor in re.findall(r"- locked (<0x[0-9a-fA-F]+>) \(a org.spongepowered.asm.mixin.transformer.MixinTransformer\)", main):
            if any("tinyremapper.TinyRemapper" in worker and "KnotClassDelegate." in worker
                   and "- waiting to lock " + monitor + " " in worker for worker in threads):
                return True
    return False


def summarize(lines):
    result = dict(remap=False, cache_hit=False, patched=False, window_backend=False,
                  snapshots=0, mixin_waits=0)
    threads = None
    for raw in lines:
        if "Remapping optifine from official to intermediary" in raw:
            result["remap"] = True
        if "Found existing patched optifine jar" in raw:
            result["cache_hit"] = True
        if " patched classes" in raw and "Found " in raw:
            result["patched"] = True
        if "Backend library: LWJGL" in raw:
            result["window_backend"] = True
        if "Full thread dump " in raw:
            if threads is not None:
                result["mixin_waits"] += int(cycle(threads))
            threads = []
            result["snapshots"] += 1
        elif threads is not None:
            if re.search(r'"[^"]+" #\d+', raw):
                if len(threads) >= 2048:
                    raise ValueError("too many threads")
                threads.append("")
            elif threads and len(threads[-1]) < 32768 and any(marker in raw for marker in
                  ("CompletableFuture.join(", "tinyremapper.TinyRemapper", "OptifineSetup.remapOptifine(",
                   "KnotClassDelegate.", "- locked <", "- waiting to lock <")):
                threads[-1] += raw
    if threads is not None:
        result["mixin_waits"] += int(cycle(threads))
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("log", type=Path)
    args = parser.parse_args()
    if not args.log.is_file() or args.log.stat().st_size > 128 << 20:
        raise SystemExit("Expected a local file up to 128 MiB.")
    with args.log.open(encoding="utf-8", errors="replace") as stream:
        result = summarize(iter(lambda: stream.readline(32768), ""))
    print(json.dumps(result))


if __name__ == "__main__":
    main()
