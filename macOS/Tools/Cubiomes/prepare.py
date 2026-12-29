# SPDX-License-Identifier: MPL-2.0
"""Verify the exact upstream sources, then apply LF's extra 1.21.5 table in staging."""
import hashlib
from pathlib import Path
import sys

base = Path(__file__).resolve().parent
output = Path(sys.argv[1])
for line in (base / "SHA256SUMS").read_text(encoding="ascii").splitlines():
    expected, relative = line.split("  ", 1)
    if Path(relative).is_absolute() or ".." in Path(relative).parts:
        raise ValueError("invalid cubiomes input")
    source = base / "Vendor" / relative
    data = source.read_bytes()
    if source.resolve() != source or hashlib.sha256(data).hexdigest() != expected:
        raise ValueError(f"cubiomes input changed: {relative}")
    target = output / relative
    target.parent.mkdir(exist_ok=True, parents=True)
    target.write_bytes(data)


def replace(filename, before, after):
    source = output / filename
    text = source.read_text(encoding="utf-8")
    if text.count(before) != 1:
        raise ValueError(f"unexpected cubiomes layout in {filename}")
    source.write_text(text.replace(before, after), encoding="utf-8")


replace("biomes.h", "    MC_26_1,", "    MC_1_21_5,\n    MC_26_1,")
replace("biomenoise.c", '#include "tables/btree262.h"', '#include "tables/btree215.h"\n#include "tables/btree262.h"')
replace("biomenoise.c", "    static const BiomeTree btree262 = {", """    static const BiomeTree btree215 = {
        btree215_steps, &btree215_param[0][0], btree215_nodes, btree215_order,
        sizeof(btree215_nodes) / sizeof(uint64_t)
    };
    static const BiomeTree btree262 = {""")
replace("biomenoise.c", "else if (mc >= MC_1_21_WD)",
        "else if (mc >= MC_1_21_5)\n        bt = &btree215;\n    else if (mc >= MC_1_21_WD)")
