#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Build native UI strings from LF's bundled dictionary and local Mac additions.

Run Tools/Localization.py <app resources> to generate localized resources.
--report PATH writes a review list of unmatched source literals. Nothing is
uploaded, no user data is inspected, and build output stays outside the tree.
"""
import argparse
from collections import defaultdict
from itertools import product
import json
from pathlib import Path
import plistlib
import re
import sys

MAC = Path(__file__).resolve().parents[1]
SHARED = MAC.parent / "PCLCS" / "Localization" / "en-US.json"
EXTRA = MAC / "Resources" / "Localization" / "en-US.json"
HAN = re.compile("[\u3400-\u9fff]")
FIELD = re.compile(r"\{([0-9]+)\}")
REQUIRED = ["语言", "界面语言", "示例文本", "欢迎使用 PCL-LF！", "启动游戏", "启动选项", "设置", "下载"]


def unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"Duplicate translation for {key!r}")
        result[key] = value
    return result


def catalog():
    values = json.loads(SHARED.read_text(encoding="utf-8"))
    additions = json.loads(EXTRA.read_text(encoding="utf-8"), object_pairs_hook=unique)
    for key, value in additions.items():
        if not key or not isinstance(value, str) or not value.strip():
            raise ValueError(f"Empty translation for {key!r}")
        if sorted(FIELD.findall(key)) != sorted(FIELD.findall(value)):
            raise ValueError(f"Changed argument list in translation for {key!r}")
    values.update(additions)
    for key in REQUIRED:
        if not values.get(key) or values[key] == key:
            raise ValueError(f"Missing required English label {key!r}")
    return values


def swift_literals(source):
    """Collect display candidates, also handling nested quoted interpolations."""
    result = set()
    length = len(source)

    def expression(pos):
        depth = 1
        while pos < length:
            c = source[pos]
            if c == '"':
                pos = literal(pos)
                continue
            if c == "(":
                depth += 1
            elif c == ")":
                depth -= 1
                if not depth:
                    return pos + 1
            pos += 1
        return pos

    def literal(pos):
        if source.startswith('"""', pos):
            end = source.find('"""', pos + 3)
            return length if end < 0 else end + 3
        if pos and source[pos-1] == "#":
            end = source.find('"#', pos + 1)
            return length if end < 0 else end + 2
        pos += 1
        parts, number = [], 0
        while pos < length:
            c = source[pos]
            if c == '"' or c == "\n":
                text = "".join(parts)
                if HAN.search(text):
                    result.add(text)
                return pos + 1
            if source.startswith("\\(", pos):
                parts.append("{"+str(number)+"}")
                number += 1
                pos = expression(pos + 2)
                continue
            if c == "\\" and pos+1 < length:
                pos += 1
                c = {"n":"\n", "r":"\r", "t":"\t"}.get(source[pos], source[pos])
            parts.append(c)
            pos += 1
        return pos

    pos = 0
    while pos < length:
        if source.startswith("//",pos):
            stop = source.find("\n",pos)
            pos = length if stop < 0 else stop+1
        elif source[pos] == '"':
            pos = literal(pos)
        else:
            pos += 1
    return result


def source_terms():
    result = defaultdict(list)
    for path in sorted((MAC / "PCLLF.SwiftUI.Core").glob("*.swift")):
        for label in swift_literals(path.read_text(encoding="utf-8")):
            result[label].append(path.name)
    return result


def core_terms():
    """Review candidates for host progress, validation and other UI messages.

    The C# protocol remains language-neutral. Only its presentation layer looks
    up these strings, and user-supplied names are passed through unchanged.
    """
    result = defaultdict(list)
    for path in sorted((MAC / "Core").glob("*.cs")):
        for line in path.read_text(encoding="utf-8").splitlines():
            if line.lstrip().startswith("//"):
                continue
            if '$"' in line:
                # Keep string-valued interpolation expressions such as
                # {request.Value<string>("id")} inside one placeholder.
                line = re.sub(r'\{[a-zA-Z_][^{}]*?"[^{}]*?\}', "{argument}", line)
            for match in re.finditer(r'(\$?)"([^"\n]*[\u3400-\u9fff][^"\n]*)"',line):
                text = match[2].replace(r"\n","\n")
                if len(text)>240 or any(x in text for x in ("=>","///","throw new",";","return new","[\\")):
                    continue
                if match[1]:
                    indexes = iter(range(len(text)))
                    text = re.sub(r"\{[^{}]+\}",lambda _: "{"+str(next(indexes))+"}",text)
                result[text].append(path.name)
    return result


def guide_terms():
    entries = json.loads((MAC / "Resources" / "Guides.json").read_text(encoding="utf-8"))
    keys = set()
    for entry in entries:
        for label in [entry["title"],entry["summary"],entry["keywords"],entry.get("body"),*entry["groups"]]:
            if label and HAN.search(label):
                keys.add(label)
    return keys


def aliases(key, value):
    # SwiftUI's LocalizedStringKey uses printf specifiers for interpolations.
    # Generate only our known plain placeholders. Numbering lets English move
    # the arguments without ever translating a username, path or lookup key.
    fields = FIELD.findall(key)
    if not fields or fields != [str(i) for i in range(len(fields))] or len(fields) > 4:
        return
    if sorted(fields) != sorted(FIELD.findall(value)):
        return
    for specifiers in product(("@", "lld", "llu", "lf"),repeat=len(fields)):
        def source_slot(m):
            return "%"+specifiers[int(m[1])]

        def translated_slot(m):
            return "%"+str(int(m[1])+1)+"$"+specifiers[int(m[1])]

        yield (FIELD.sub(source_slot,key.replace("%","%%")),
               FIELD.sub(translated_slot,value.replace("%","%%")))


def build(folder, values, candidates):
    english = values.copy()
    for key in candidates:
        if key in values:
            english.update(aliases(key,values[key]))
    # Explicit zh-Hans values let a user choose Chinese even when macOS is
    # configured in English. Avoid redirecting unrelated app/system resources.
    for language, mapping in [("en",english),("zh-Hans",{key:key for key in english})]:
        target = folder / (language+".lproj")
        target.mkdir(parents=True,exist_ok=True)
        (target / "Localizable.strings").write_bytes(plistlib.dumps(mapping,fmt=plistlib.FMT_BINARY))
    (folder / "en.lproj" / "Native.strings").write_bytes(plistlib.dumps(values,fmt=plistlib.FMT_BINARY))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output",nargs="?",type=Path)
    parser.add_argument("--report",type=Path)
    parser.add_argument("--core-report",type=Path)
    parser.add_argument("--check",action="store_true")
    parser.add_argument("--strict",action="store_true",help="Fail on missing native labels or built-in guide translations.")
    args = parser.parse_args()
    values = catalog()
    candidates = source_terms()
    missing = {key:candidates[key] for key in sorted(candidates) if key not in values}
    if args.output:
        build(args.output,values,candidates)
    if args.report:
        args.report.write_text(json.dumps(missing,ensure_ascii=False,indent=2)+"\n",encoding="utf-8")
    if args.core_report:
        core = {key:paths for key,paths in core_terms().items() if key not in values}
        args.core_report.write_text(json.dumps(core,ensure_ascii=False,indent=2)+"\n",encoding="utf-8")
    if args.check:
        print(f"{len(values)} translations; {len(candidates)-len(missing)} of {len(candidates)} Swift source literals found.")
    if args.strict:
        missing_guides = guide_terms()-set(values)
        if missing or missing_guides:
            raise ValueError(f"{len(missing)} unmatched Swift literals, {len(missing_guides)} missing guide translations")
    if not (args.check or args.output or args.report or args.core_report or args.strict):
        parser.error("Choose an output directory, --report or --check.")


if __name__ == "__main__":
    try:
        main()
    except (OSError,ValueError) as exc:
        sys.exit(str(exc))
