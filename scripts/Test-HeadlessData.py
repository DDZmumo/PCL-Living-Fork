#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Check real world-backup transactions, crash diagnosis and preview boundaries."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile


def smoke(dll, where):
    workspace = where / "临时 工作区"
    def run(*args, code=0):
        result = subprocess.run(["dotnet", str(dll), *args], capture_output=True, encoding="utf-8", timeout=30,
                                env=dict(os.environ, HOME=str(where), USERPROFILE=str(where), LOCALAPPDATA=str(where),
                                         APPDATA=str(where), DOTNET_CLI_HOME=str(where)), cwd=where)
        assert result.returncode == code and not (result.stdout if code else result.stderr), result
        return json.loads(result.stderr if code else result.stdout)
    options = ["--workspace", str(workspace)]
    run("init", *options)
    run("init", *options, code=1)
    save = workspace / 'saves' / '保存 A'
    save.mkdir(parents=True)
    level = save / 'level.dat'
    level.write_bytes(b"previous")
    run("backup", *options, "--world", "../invalid", code=1)
    point = run("backup", *options, "--world", save.name)
    assert run("history", *options) == [point]
    level.write_bytes(b"new")
    run("restore", *options, "--point", point["id"], code=4)
    assert level.read_bytes() == b"new"
    restored = run("restore", *options, "--point", point["id"], "--decision", "restore")
    assert level.read_bytes() == b"previous" and restored["undo"]
    run("restore", *options, "--point", restored["undo"], "--decision", "restore")
    assert level.read_bytes() == b"new" and len(run('history', *options)) == 3
    assert not list(save.parent.glob(".pcl-world-*"))

    # The same ordinary instance must see the same saves as launch, even before
    # the desktop has initialized VersionArgumentIndieV2.
    version = workspace / "versions" / "probe"
    instance = [*options, "--instance", version.name]
    mods = version / "mods"
    mods.mkdir(parents=True)
    (version / "saves").mkdir()
    setup = version / "PCL" / "Setup.ini"
    shared = run("backup", *instance, "--world", save.name)
    assert shared in run("history", *options)
    mod = mods / "fixture.jar"
    mod.write_bytes(b"present")
    assert not run("history", *instance)
    mod.unlink()
    private = version / "saves" / save.name / "level.dat"
    private.parent.mkdir()
    private.write_bytes(b"private")
    isolated = run("backup", *instance, "--world", save.name)
    assert run("history", *instance) == [isolated]
    private.write_bytes(b"edited")
    run("restore", *instance, "--point", isolated["id"], "--decision", "restore")
    assert private.read_bytes() == b"private" and level.read_bytes() == b"new"
    # Deleting the last private world changes automatic launch/backup selection.
    # History must still offer its point, and restore must not touch its shared namesake.
    private.unlink()
    private.parent.rmdir()
    (version / "saves").rmdir()
    shared_again = run("backup", *instance, "--world", save.name)
    assert shared_again in run("history", *options)
    history = run("history", *instance)
    assert shared_again in history and isolated in history
    assert shared_again["scope"] == "shared" and isolated["scope"] == "instance"
    level.write_bytes(b"shared after deletion")
    # Ambiguous or corrupt entries in the other store must never redirect a restore.
    shared_point, = (workspace / "backup-store").glob(f"world-backups/*/points/{shared_again['id']}")
    collision = shared_point.with_name(isolated["id"])
    collision.mkdir()
    run("restore", *instance, "--point", isolated["id"], "--decision", "restore", code=1)
    assert not private.exists() and level.read_bytes() == b"shared after deletion"
    collision.rmdir()
    restored = run("restore", *instance, "--point", isolated["id"], "--decision", "restore")
    assert restored["undo"] is None and private.read_bytes() == b"private"
    assert level.read_bytes() == b"shared after deletion"
    assert isolated in run("history", *instance)
    assert not setup.exists()
    setup.parent.mkdir(exist_ok=True)
    for settings in (b"VersionArgumentIndie:2\n", b"VersionArgumentIndie:1\nVersionArgumentIndieV2:False\n"):
        setup.write_bytes(settings)
        history = run("history", *instance)
        assert shared in history and isolated not in history and setup.read_bytes() == settings
        run("restore", *instance, "--point", isolated["id"], "--decision", "restore", code=1)
        assert level.read_bytes() == b"shared after deletion" and private.read_bytes() == b"private"

    coords = ["--folder", str(save), "--x", "-1", "--z", "-1"]
    info = run("world", *coords, "--y", "90", "--radius", "1")
    assert info['status'] == 'Missing' and info['area']['loaded'] == 0 and not (save / '.unused-cache').exists(), info
    run("world", *coords, "--y", "130", "--dimension", "nether", code=1)
    run("world", *coords, "--y", "30", "--dimension", "wrong", code=2)
    log = where / "latest.log"
    log.write_text("Authorization: Bearer secret-fixture\njava.lang.OutOfMemoryError: Java heap space\n", encoding="utf-8")
    report = run("crash", "--file", str(log))
    assert '内存不足' in report['reasons'] and 'secret-fixture' not in str(report), report
    run("crash", "--file", str(where / 'missing.log'), code=1)
    bogus = where / 'bad.schem'
    bogus.write_bytes(b'bad data')
    run("schematic", "--file", str(bogus), code=1)
    print('PASS backup, history, restore, undo, world bounds, crash redaction and corrupt schematic')


if __name__ == '__main__':
    with tempfile.TemporaryDirectory(prefix='pcllf-data-') as path:
        smoke(Path(sys.argv[1]).resolve(strict=True), Path(path).resolve())
