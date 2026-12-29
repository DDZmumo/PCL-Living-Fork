#!/bin/bash
# SPDX-License-Identifier: MPL-2.0
set -euo pipefail
if [[ $# -ne 1 ]]; then echo "usage: build.sh OUTPUT_JAR" >&2; exit 2; fi
base="$(cd "$(dirname "$0")" && pwd)"
out="$1"
mkdir -p "$(dirname "$out")"
temp="$(mktemp -d "$(dirname "$out")/.world-worker.XXXXXXXX")"
trap 'rm -rf "$temp"' EXIT
mkdir "$temp/classes"
unset _JAVA_OPTIONS JAVA_TOOL_OPTIONS JDK_JAVA_OPTIONS CLASSPATH
javac -J-Xmx192m --release 17 -g:none -proc:none -encoding UTF-8 -Xlint:all -Werror \
    -d "$temp/classes" "$base/src/Worker.java" "$base/src/GameSymbols.java" "$base/src/VanillaLevel.java"
# Avoid depending on newer jar --date flags, which vary between supported JDKs.
python3 - "$temp" <<'PY'
from pathlib import Path
import sys
import zipfile
root = Path(sys.argv[1])
classes = root / 'classes'
with zipfile.ZipFile(root / 'WorldGenWorker.jar', 'w', compression=zipfile.ZIP_DEFLATED) as output:
    for file in sorted(classes.rglob('*.class')):
        name = file.relative_to(classes).as_posix()
        if not name.startswith('org/pcllf/world/') or file.is_symlink():
            raise ValueError('Unexpected world worker input')
        info = zipfile.ZipInfo(name, date_time=(1980, 1, 1, 0, 0, 2))
        info.external_attr = 0o100644 << 16
        output.writestr(info, file.read_bytes(), compress_type=zipfile.ZIP_DEFLATED)
PY
mv "$temp/WorldGenWorker.jar" "$out"
