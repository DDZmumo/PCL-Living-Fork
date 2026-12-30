#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Smoke-test a built PCLLF.Headless.dll with the dotnet on PATH."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import tempfile


def check_dependencies(dll):
    runtime = json.loads(dll.with_suffix(".runtimeconfig.json").read_text(encoding="utf-8-sig"))["runtimeOptions"]
    deps = json.loads(dll.with_suffix(".deps.json").read_text(encoding="utf-8-sig"))
    # Inspect framework, package and asset names, excluding unrelated data such as package hashes.
    names = list(deps["libraries"])
    if "framework" in runtime:
        names.append(runtime["framework"]["name"])
    for kind in ("frameworks", "includedFrameworks"):
        names.extend(item["name"] for item in runtime.get(kind, []))
    for target in deps["targets"].values():
        names.extend(target)
        for package in target.values():
            for kind in ("dependencies", "runtime", "runtimeTargets"):
                names.extend(package.get(kind, {}))
    for name in names:
        for dependency in ("windowsdesktop", "wpf", "presentationframework", "presentationcore", "windowsbase"):
            assert dependency not in name.lower(), f"Unexpected desktop dependency: {name}"


def snapshot(root):
    if not root.exists():
        return {}
    return {str(path.relative_to(root)): (path.stat().st_mtime_ns, path.read_bytes() if path.is_file() else None)
            for path in (root, *root.rglob("*"))}


def release(root, name, version, setup="", encoding="utf-8"):
    folder = root / "versions" / name
    folder.mkdir(parents=True)
    metadata = {
        "id": name, "clientVersion": version, "mainClass": "net.minecraft.client.main.Main",
        "type": "release", "releaseTime": "2023-06-12T13:25:51Z", "libraries": [],
    }
    (folder / f"{name}.json").write_text(json.dumps(metadata, ensure_ascii=False), encoding=encoding)
    if setup:
        (folder / "PCL").mkdir()
        (folder / "PCL" / "Setup.ini").write_text(setup, encoding="utf-8")
    return folder


def smoke(dll, work):
    home = work / "home"
    home.mkdir()
    env = os.environ.copy()
    for key in ("HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "DOTNET_CLI_HOME",
                "XDG_CONFIG_HOME", "XDG_CACHE_HOME", "XDG_DATA_HOME", "TMPDIR", "TEMP", "TMP"):
        env[key] = str(home)
    env.update(DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1")
    root = work / "我的 游戏"

    def run(*args, code=0, error=None):
        before = snapshot(root)
        result = subprocess.run(["dotnet", str(dll), *args], cwd=work, env=env, timeout=30,
                                capture_output=True, encoding="utf-8")
        assert before == snapshot(root), f"Command changed the game directory: {args}"
        assert result.returncode == code, result
        if error:
            assert not result.stdout and json.loads(result.stderr)["error"] == error, result
        else:
            assert not result.stderr, result
        return result.stdout

    for args in [("--help",), ("scan", "--help")]:
        assert "scan --root" in run(*args), args
    for args in [(), ("scan",), ("scan", "--root"), ("scan", "--root", "--help"),
                 ("scan", "--root", " "), ("scan", "--root", str(root), "extra"), ("unknown",)]:
        run(*args, code=2, error="invalid_arguments")
    run("scan", "--root", str(root), code=1, error="scan_failed")
    run("java", "--executable", str(work / "missing" / "java"), code=1, error="java_unavailable")
    player = json.loads(run("account", "--offline", "TestPlayer"))
    assert player["name"] == "TestPlayer" and len(player["uuid"].replace("-", "")) == 32, player
    run("account", "--provider", "microsoft", code=3, error="authorization_required")
    run("account", "--offline", 'bad"name', code=1, error="account_failed")
    run("java", "--unexpected", "option", code=2, error="invalid_arguments")
    root.mkdir()
    empty = json.loads(run("scan", "--root", str(root)))
    assert empty["root"] == str(root) and empty["instances"] == [] and empty["selectedId"] is None, empty

    chosen = release(root, "我的 世界", "1.20.1", encoding="gb18030")
    favorite = release(root, "Favorite", "1.19.4", "IsStar:True\n")
    # Probe the actual filesystem, including case-insensitive macOS volumes.
    case_sensitive = not favorite.with_name("favorite").exists()
    hidden = release(root, "favorite" if case_sensitive else "Hidden", "1.21.1",
                     "IsStar:True\nDisplayType:1\n")
    ignored = release(root, "安装中", "1.18.2")
    (ignored / ".pclignore").touch()
    broken = root / "versions" / "broken"
    broken.mkdir()
    (broken / "broken.json").write_text("{", encoding="utf-8")
    (root / "PCL.ini").write_text(f"Version:{chosen.name}\n", encoding="gb18030")

    catalog = json.loads(run("scan", "--root", str(root) + os.sep))
    assert catalog["root"] == str(root), catalog
    rows = {entry["id"]: entry for entry in catalog["instances"]}
    expected = {
        favorite: (-1, True, 1, "1.19.4"),
        hidden: (1, True, 1, "1.21.1"),
        broken: (6, False, 0, None),
        chosen: (3, False, 1, "1.20.1"),
    }
    assert len(catalog["instances"]) == len(expected) and set(rows) == set(map(str, expected)), catalog
    for folder, fields in expected.items():
        row = rows[str(folder)]
        assert row["name"] == folder.name and not row["managed"] and row["managedId"] is None, row
        assert (row["card"], row["starred"], row["state"], row["minecraftVersion"]) == fields, row
    assert catalog["selectedId"] == str(chosen), catalog
    if os.name != "nt":
        # Shared's legacy file API interprets ':' and backslash as Windows path syntax.
        # A valid Unix directory must not silently be reported as empty.
        unsupported = work / "game:1"
        release(unsupported, "valid", "1.20.1")
        run("scan", "--root", str(unsupported), code=1, error="scan_failed")
        release(root, "name:1", "1.20.1")
        run("scan", "--root", str(root), code=1, error="scan_failed")
    print("PASS headless CLI and read-only scan. Case-only names:",
          "passed" if case_sensitive else "skipped on case-insensitive filesystem")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("dll", type=Path, help="Absolute path to PCLLF.Headless.dll")
    args = parser.parse_args()
    if not __debug__:
        parser.error("Run without -O to enable test assertions")
    if not args.dll.is_absolute() or not args.dll.is_file():
        parser.error("Specify the absolute path to the built DLL")
    check_dependencies(args.dll)
    with tempfile.TemporaryDirectory(prefix="pcllf-headless-") as tmp:
        smoke(args.dll, Path(tmp).resolve())
