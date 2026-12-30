#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Exercise the shipped CLI across a loopback HTTP transport and an interrupted response."""
import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import io
import json
import os
from pathlib import Path
import signal
import shutil
import subprocess
import sys
import tempfile
import threading
import zipfile


def bundle(data):
    result = io.BytesIO()
    with zipfile.ZipFile(result, "w") as archive:
        archive.writestr('local.json', json.dumps({
            "id": "local", "clientVersion": "1.20.1", "type": "release", "mainClass": "example.Main",
            "libraries": [], "downloads": {"client": {"sha1": hashlib.sha1(data).hexdigest()}}
        }))
        archive.writestr('local.jar', data)
    return result.getvalue()


def smoke(dll, where):
    payload = bundle(b"local-archive")
    digest = hashlib.sha256(payload).hexdigest()
    opened, release = threading.Event(), threading.Event()
    requests = []

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_GET(self):
            requests.append(self.path)
            self.send_response(200)
            self.send_header("Content-Length", str(len(payload)))
            self.end_headers()
            if self.path == '/hang':
                self.wfile.write(payload[:8])
                self.wfile.flush()
                opened.set()
                release.wait(timeout=20)
                return
            self.wfile.write(payload[:8] if self.path == '/retry' and requests.count('/retry') == 1 else payload)

    server = ThreadingHTTPServer(('127.0.0.1', 0), Handler)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    base = "http://127.0.0.1:" + str(server.server_port)
    try:
        workspace = where / 'scratch'
        common = ['dotnet', str(dll)]
        args = ['--workspace', str(workspace)]
        subprocess.run(common + ['init', *args], cwd=where, check=True, stdout=subprocess.PIPE, timeout=10)
        install = [*common, 'install', *args, '--instance', 'local']
        def request(route, sha):
            return [*install, '--url', base + route, '--sha256', sha]
        if os.name != 'nt':
            child = subprocess.Popen(request('/hang', digest), cwd=where, stdout=subprocess.PIPE,
                                     stderr=subprocess.PIPE, start_new_session=True)
            try:
                assert opened.wait(12), 'did not reach HTTP fixture'
                child.send_signal(signal.SIGINT)
                out, error = child.communicate(timeout=12)
                assert child.returncode == 130 and not out and json.loads(error)['error'] == 'canceled', (out, error)
            finally:
                release.set()
                if child.poll() is None:
                    child.kill()
                    child.wait()
        wrong = subprocess.run(request('/wrong', 'b' * 64), cwd=where, capture_output=True, timeout=12)
        assert wrong.returncode == 1 and not wrong.stdout and requests.count('/wrong') == 1, wrong
        assert not list((workspace / 'downloads').iterdir()) and not (workspace / 'versions').exists()
        done = subprocess.run(request('/retry', digest), cwd=where, capture_output=True, timeout=12, check=True)
        assert requests.count('/retry') == 2 and not done.stderr, done
        target = Path(json.loads(done.stdout)['target'])
        assert (target / "local.jar").read_bytes() == b'local-archive'
        next_zip = where / "next.zip"
        next_zip.write_bytes(bundle(b"replacement"))
        source = ['--archive', str(next_zip)]
        def plan():
            result = subprocess.run([*common, 'install-plan', *args, '--instance', 'local', *source],
                                    cwd=where, capture_output=True, timeout=12, check=True)
            data = json.loads(result.stdout)
            assert data["scope"] == "version-directory" and data["replacesExisting"]
            assert data["sha256"].lower() == hashlib.sha256(next_zip.read_bytes()).hexdigest()
            return data["confirmation"]

        def replace(confirmation, code=4):
            command = install + source + ['--decision', 'replace']
            if confirmation is not None:
                command.extend(['--confirmation', confirmation])
            result = subprocess.run(command, cwd=where, capture_output=True, timeout=12)
            assert result.returncode == code, result
            if code:
                assert not result.stdout and json.loads(result.stderr)['error'] == 'decision_required', result
                assert not (workspace / "install-backups").exists()
                assert not list(workspace.glob('.pcl-install-*'))
            return result

        original = plan()
        assert len(original) == 64 and plan() == original
        replace(None)
        replace("0" * 64)
        approved = next_zip.read_bytes()
        next_zip.write_bytes(bundle(b"swapped"))
        replace(original)
        next_zip.write_bytes(approved)
        profile = target / "local.json"
        previous = profile.read_bytes()
        profile.write_bytes(previous + b' ')
        replace(original)
        profile.write_bytes(previous)
        config = target / "config" / "fixture.txt"
        config.parent.mkdir()
        config.write_bytes(b'before')
        world = target / "saves" / "测试世界" / "level.dat"
        world.parent.mkdir(parents=True)
        world.write_bytes(b'world-1')
        prior = plan()
        assert prior == plan()
        # Preserve byte length and mtime to rule out metadata-only approvals.
        stamp = config.stat()
        config.write_bytes(b'edited')
        os.utime(config, ns=(stamp.st_atime_ns, stamp.st_mtime_ns))
        replace(prior)
        edited = plan()
        assert edited != prior and config.read_bytes() == b'edited'
        world.write_bytes(b'world-2')
        replace(edited)
        assert plan() != edited and world.read_bytes() == b'world-2'
        assert (target / "local.jar").read_bytes() == b'local-archive'
        if os.name != 'nt':
            # A pipe has no writer. Reading it like a normal file would block the command.
            def refuse_plan(archive=next_zip):
                refused = subprocess.run([*common, 'install-plan', *args, '--instance', 'local',
                                          '--archive', str(archive)], cwd=where, capture_output=True, timeout=12)
                assert refused.returncode == 1 and not refused.stdout, refused
                assert json.loads(refused.stderr)['error'] == 'install-plan_failed', refused

            special = world.parent / "special"
            special.symlink_to(next_zip)
            try:
                refuse_plan()
            finally:
                special.unlink()
            # Admission reads the management hints before walking the rest of the version.
            pcl = target / "PCL"
            pcl.mkdir(exist_ok=True)
            pipe_zip = where / "pipe.zip"
            for pipe in (special, pcl / "InstanceDefinition.json", pcl / "config.json", profile, pipe_zip):
                saved = pipe.read_bytes() if pipe.exists() else None
                if saved is not None:
                    pipe.unlink()
                os.mkfifo(pipe)
                try:
                    refuse_plan(pipe_zip if pipe == pipe_zip else next_zip)
                finally:
                    pipe.unlink()
                    if saved is not None:
                        pipe.write_bytes(saved)
        # Keep the directory-identity test independent of the file changes above.
        original = plan()
        temporary = target.with_name("detached")
        target.rename(temporary)
        replace(original)
        assert not target.exists()
        shutil.copytree(temporary, target)
        replace(original)
        assert (target / "local.jar").read_bytes() == b'local-archive'
        confirmed = plan()
        assert original != confirmed
        update = replace(confirmed, code=0)
        assert (Path(json.loads(update.stdout)['backup']) / "local.jar").read_bytes() == b'local-archive'
        backup = Path(json.loads(update.stdout)['backup'])
        assert (backup / config.relative_to(target)).read_bytes() == b'edited'
        assert (backup / world.relative_to(target)).read_bytes() == b'world-2'
        assert (target / "local.jar").read_bytes() == b'replacement'
        assert not list(workspace.glob('.pcl-install-*'))
        print("PASS loopback truncation + retry, hash mismatch, stale confirmations, atomic publish and backup" +
              (", SIGINT cleanup" if os.name != 'nt' else " (SIGINT tested on Unix only)"))
    finally:
        release.set()
        server.shutdown()
        thread.join(timeout=10)
        server.server_close()


if __name__ == '__main__':
    with tempfile.TemporaryDirectory(prefix='pcllf-http-') as temp:
        smoke(Path(sys.argv[1]).resolve(strict=True), Path(temp).resolve())
