#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Build a tiny, owned JVM fixture to test the product CLI without a game installation."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import zipfile


def test(dll, home):
    java = home / 'bin' / ('java.exe' if os.name == 'nt' else 'java')
    javac = home / 'bin' / ('javac.exe' if os.name == 'nt' else 'javac')
    assert java.is_file() and javac.is_file()
    with tempfile.TemporaryDirectory(prefix="pcllf-jvm-") as tmp:
        base = Path(tmp).resolve()
        # Deliberately cover both a Western and a Chinese Windows code page.
        workspace = base / "临时 한 工作区"
        root = workspace / "versions" / "fixture"
        env = dict(os.environ, HOME=str(base), USERPROFILE=str(base), APPDATA=str(base), LOCALAPPDATA=str(base),
                   XDG_CACHE_HOME=str(base), XDG_CONFIG_HOME=str(base), DOTNET_CLI_HOME=str(base))
        def run(*args, code=0):
            result = subprocess.run(['dotnet', str(dll), args[0], '--workspace', str(workspace), *args[1:]],
                                    timeout=45, cwd=base, env=env, capture_output=True, encoding="utf-8")
            assert result.returncode == code, result
            assert not (result.stderr if code == 0 else result.stdout), result
            return json.loads(result.stdout if code == 0 else result.stderr)

        run("init")
        source = base / 'SmokeGame.java'
        source.write_text('''import java.nio.file.*;
import java.util.*;
public class SmokeGame {
    public static void main(String[] args) throws Exception {
        if (!Files.isSameFile(Paths.get(""), Paths.get(args[0]))) throw new Exception("working directory");
        if (Arrays.asList(args).contains("localhost:25565") &&
            SmokeGame.class.getResource("/extra-path-marker") == null) throw new Exception("lost class path entry");
        Files.write(Paths.get("observed.txt"), Arrays.asList(args));
        if (args[1].equals("Silent")) return;
        System.out.println("Created textures test-atlas");
        if (args[1].equals("Crash")) System.exit(23);
    }
}
''', encoding='utf-8')
        subprocess.run([str(javac), '-encoding', 'UTF-8', str(source)], check=True, timeout=30, cwd=base, env=env)
        root = base / 'source'
        root.mkdir(parents=True)
        (root / 'PCL').mkdir()
        (root / 'PCL' / 'Setup.ini').write_text("VersionArgumentIndieV2:True\n", encoding="utf-8")
        jar = root / 'fixture.jar'
        with zipfile.ZipFile(jar, 'w') as output:
            output.write(base / 'SmokeGame.class', 'SmokeGame.class')
        profile = {"id": "fixture", "clientVersion": "1.20.1", "type": "release", "mainClass": "SmokeGame",
                   "releaseTime": "2023-06-12T13:25:51Z", "libraries": [],
                   "downloads": {"client": {"sha1": hashlib.sha1(jar.read_bytes()).hexdigest()}},
                   "javaVersion": {"majorVersion": 8},
                   "arguments": {"jvm": ["-cp", "${classpath}"],
                                 "game": ["${game_directory}", "${auth_player_name}", "${version_name}",
                                          "--width", "${resolution_width}", "--height", "${resolution_height}"]}}
        (root / 'fixture.json').write_text(json.dumps(profile), encoding='utf-8')
        package = base / 'local.zip'
        with zipfile.ZipFile(package, 'w') as archive:
            for item in root.rglob('*'):
                if item.is_file():
                    archive.write(item, item.relative_to(root))
        install = ['--instance', 'fixture', '--archive', str(package)]
        assert not run('install-plan', *install)['replacesExisting']
        assert not (workspace / 'versions' / 'fixture').exists()
        installed = run('install', *install)
        root = Path(installed['target'])
        jar = root / 'fixture.jar'
        assert root == workspace / 'versions' / 'fixture' and jar.exists()
        assert run('install-plan', *install)['replacesExisting']
        run('install', *install, code=4)
        args = ['--instance', 'fixture', '--java', str(java), '--memory', '384']
        run('launch', *args, code=3)
        planned = run('plan', *args, '--offline', 'Player')
        assert not planned['started'] and not (root / 'observed.txt').exists(), planned
        assert not list(workspace.glob('.pcl-natives-*'))
        if os.name == 'posix':
            # Neither the identity probe nor the JAR metadata fallback may open a FIFO.
            for item in (root / 'fixture.json', jar):
                held = item.with_suffix('.saved')
                item.rename(held)
                try:
                    os.mkfifo(item)
                    assert run('plan', *args, '--offline', 'Player', code=1)['error'] == 'plan_failed'
                    item.unlink()
                    item.symlink_to(package)
                    assert run('plan', *args, '--offline', 'Player', code=1)['error'] == 'plan_failed'
                finally:
                    item.unlink(missing_ok=True)
                    held.rename(item)
        # Both preflight and actual process creation must reject an interrupted update
        # or world restore, without writing, clearing or recovering the pending journal.
        game_key = str(root).upper() if os.name == 'nt' else str(root)
        store = workspace / 'backup-store' / 'world-backups' / hashlib.sha256(game_key.encode()).hexdigest()
        for journal in (root / 'PCL' / 'PackUpdateBackups' / 'test' / 'transaction.json',
                        store / 'transactions' / 'test.json'):
            journal.parent.mkdir(parents=True, exist_ok=True)
            journal.write_bytes(b'{"complete":false}')
            for operation in ('plan', 'launch'):
                error = run(operation, *args, '--offline', 'Player', code=1)
                assert error['error'] == operation + '_failed', error
                assert not (root / 'observed.txt').exists() and journal.read_bytes() == b'{"complete":false}'
            journal.unlink()
        silent = run('launch', *args, '--offline', 'Silent', code=1)
        assert silent['error'] == 'game_not_ready' and silent['exitCode'] == 0, silent
        (root / 'observed.txt').unlink()
        world = root / 'saves' / '测试 🧭 World'
        world.mkdir(parents=True)
        (world / 'level.dat').write_bytes(b'game fixture')
        # A real, intact level must not bypass the same version check as the desktop flow.
        manifest = root / 'fixture.json'
        previous = dict(profile, clientVersion="1.19.4", releaseTime="2023-03-14T12:00:00Z")
        manifest.write_text(json.dumps(previous), encoding='utf-8')
        for operation in ("plan", "launch"):
            error = run(operation, *args, '--offline', 'Player', '--world', world.name, code=1)
            assert error['error'] == operation + '_failed' and not (root / 'observed.txt').exists(), error
        old_server = run("launch", *args, "--offline", "Player", "--server", "[::1]:25570")
        assert old_server["ready"]
        assert (root / 'observed.txt').read_text(encoding="utf-8").splitlines()[-4:] == ["--server", "::1", "--port", "25570"]
        (root / 'observed.txt').unlink()

        snapshot = dict(profile, clientVersion="1.20", type="snapshot", releaseTime="2023-04-04T23:59:59Z")
        manifest.write_text(json.dumps(snapshot), encoding='utf-8')
        assert run("plan", *args, "--offline", "Player", "--world", world.name, code=1)["error"] == "plan_failed"
        snapshot["releaseTime"] = "2023-04-05T00:00:00Z"
        manifest.write_text(json.dumps(snapshot), encoding='utf-8')
        assert not run("plan", *args, "--offline", "Player", "--world", world.name)["started"]
        assert not (root / "observed.txt").exists()

        # A new target supersedes both standalone and equals-form targets. Preserve unrelated arguments.
        profile["arguments"]["game"].extend(["--quickPlayRealms", "123", "--quickPlaySingleplayer=old",
                                              "--quickPlayMultiplayer", "old.invalid", "--server=example.invalid", "--port", "25599"])
        manifest.write_text(json.dumps(profile), encoding='utf-8')
        played = run('launch', *args, '--offline', 'Player', '--world', world.name)
        assert played['exitCode'] == 0 and played['ready'] and played['processId'] > 0, played
        lines = (root / 'observed.txt').read_text(encoding="utf-8").splitlines()
        assert lines[1:] == ['Player', 'fixture', '--width', '854', '--height', '480', '--quickPlaySingleplayer', world.name], lines
        failed = run('launch', *args, '--offline', 'Crash', code=1)
        assert failed['error'] == 'game_exit' and failed['exitCode'] == 23, failed
        (root / 'observed.txt').unlink()
        # The host JDK can be 25 or later. Use a compatible loader for this dependency fixture.
        lib = workspace / 'libraries' / 'net' / 'fabricmc' / 'fabric-loader' / '0.17.0' / 'fabric-loader-0.17.0.jar'
        lib.parent.mkdir(parents=True)
        # Also exercise a class path whose relative spelling cannot be round-tripped.
        (root / "附加 한").mkdir()
        (root / "附加 한" / "extra-path-marker").write_text("test", encoding="ascii")
        profile['arguments']['jvm'][-1] += '${classpath_separator}${game_directory}/附加 한'
        with zipfile.ZipFile(lib, 'w') as archive:
            archive.writestr('marker', 'test')
        profile['libraries'].append({'name': 'net.fabricmc:fabric-loader:0.17.0'})
        (root / 'fixture.json').write_text(json.dumps(profile), encoding='utf-8')
        mods = root / 'mods'
        mods.mkdir()
        with zipfile.ZipFile(mods / 'example.jar', 'w') as archive:
            archive.writestr('fabric.mod.json', json.dumps({'id': 'example', 'schemaVersion': 1, 'version': '1.0.0',
                                                         'depends': {'provider': '*'}}))
        assert run('launch', *args, '--offline', 'Player', code=4)['error'] == 'decision_required'
        run('launch', *args, '--offline', 'Player', '--decision', 'cancel', code=130)
        assert not (root / 'observed.txt').exists()
        server = 'localhost:25565'
        allowed = run('launch', *args, '--offline', 'Player', '--server', server, '--decision', 'continue')
        assert allowed['libraryCount'] == 2 and allowed['exitCode'] == 0, allowed
        observed = (root / 'observed.txt').read_text(encoding="utf-8").splitlines()
        assert observed[1:] == ['Player', 'fixture', '--width', '854', '--height', '480', '--quickPlayMultiplayer', server], observed
        assert not list(workspace.glob('.pcl-natives-*'))
        (root / 'observed.txt').unlink()
        with jar.open('ab') as output:
            output.write(b'x')
        run('launch', *args, '--offline', 'Player', '--decision', 'continue', code=1)
        assert not (root / 'observed.txt').exists()
    print('PASS JVM working directory, legacy and Unicode Quick Play targets, plan, login requirement, loader decisions, ready, exit and digest refusal')


if __name__ == '__main__':
    test(Path(sys.argv[1]).resolve(strict=True), Path(sys.argv[2] if len(sys.argv) > 2 else
         os.environ.get('JAVA_HOME') or Path(shutil.which('javac')).resolve().parents[1]))
