# SPDX-License-Identifier: MPL-2.0
import hashlib
import io
import json
import os
from pathlib import Path
import sys
import tarfile
import tempfile
import unittest
from unittest.mock import patch
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[3] / "src/Avalonia"))
import install


class InstallerTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.home = Path(scratch.name)
        self.root = self.home / "程序目录 1"
        self.scope = install.exclusive(self.root)
        self.scope.__enter__()
        self.addCleanup(self.scope.__exit__, None, None, None)
        self.app = install.Installation(self.root, "linux-x64")
        self.user = self.home / "profile"
        self.user.write_bytes(b"user settings")
        env = patch.dict(os.environ, XDG_DATA_HOME=str(self.home / "desktop"))
        env.start()
        self.addCleanup(env.stop)

    def package(self, value, extra=None, rid="linux-x64"):
        entry = install.ENTRIES[rid]
        files = {entry: value}
        if extra:
            files.update(extra)
        manifest = {"channel": "preview", "rid": rid, "product": install.PRODUCT,
                    "mode": "app" if rid == "osx-arm64" else "standalone",
                    "files": {name: hashlib.sha256(data).hexdigest() for name, data in files.items()}}
        files[(Path(entry).parent / "preview.json").as_posix()] = json.dumps(manifest).encode()
        path = self.home / "fixture"
        prefix = install.APP if rid == "osx-arm64" else "PCLLF"
        if rid == "win-x64":
            with zipfile.ZipFile(path, "w") as package:
                for name, content in files.items():
                    package.writestr(prefix + "/" + name, content)
        else:
            with tarfile.open(path, "w:gz") as package:
                for name, content in files.items():
                    item = tarfile.TarInfo(prefix + "/" + name)
                    item.size = len(content)
                    package.addfile(item, io.BytesIO(content))
        return path, install.digest(path)

    def assert_active(self, content):
        app = install.Installation(self.root, "linux-x64")
        app.verify()
        self.assertEqual(content, (app.current / "PCLLF.Linux").read_bytes())
        self.assertEqual(b"user settings", self.user.read_bytes())

    def test_install_upgrade_rollback_uninstall(self):
        first = self.package(b"A")
        self.app.install(*first)
        self.app.install(*first)
        self.assert_active(b"A")
        self.app.install(*self.package(b"B"))
        self.assert_active(b"B")
        self.app.activate(self.app.state["previous"])
        self.assert_active(b"A")
        self.app.uninstall()
        self.assertFalse(self.app.current.exists())
        self.assertEqual(b"user settings", self.user.read_bytes())

    def test_failed_commit_restores_executable(self):
        self.app.install(*self.package(b"A"))
        self.app.install(*self.package(b"B"))
        with patch.object(install, "save", side_effect=[None, PermissionError("fixture")]):
            # Preserve the real pending marker for the recovery branch.
            install.atomic(self.app.pending, json.dumps(dict(old=self.app.state["active"],
                                                          new=self.app.state["previous"])).encode())
            with self.assertRaises(PermissionError):
                self.app.activate(self.app.state["previous"])
        self.assert_active(b"B")
        self.assertFalse(self.app.pending.exists())

    def test_interrupted_between_renames(self):
        self.app.install(*self.package(b"A"))
        self.app.install(*self.package(b"B"))
        old = self.app.state["active"]
        install.save(self.app.pending, dict(old=old, new=self.app.state["previous"]))
        self.app.current.rename(self.app.versions / old)
        self.assert_active(b"B")

    def test_refuse_tampering_or_extra_user_files(self):
        self.app.install(*self.package(b"A"))
        path, _ = self.package(b"corrupt")
        with self.assertRaises(ValueError):
            self.app.install(path, "0" * 64)
        self.assert_active(b"A")
        extra = self.app.current / "user-file"
        extra.write_bytes(b"owned")
        with self.assertRaises(ValueError):
            self.app.uninstall()
        self.assertEqual(b"owned", extra.read_bytes())

    def test_unmanaged_directory_blocks_switch_or_partial_cleanup(self):
        self.app.install(*self.package(b"A"))
        empty = self.app.current / "my-directory"
        empty.mkdir()
        with self.assertRaises(ValueError):
            self.app.install(*self.package(b"B"))
        self.assertTrue(empty.exists())
        empty.rmdir()
        (self.app.versions / "unmanaged").mkdir()
        with self.assertRaises(ValueError):
            self.app.uninstall()
        self.assert_active(b"A")

    @unittest.skipUnless(sys.platform == "darwin", "macOS quarantine")
    def test_quarantine_remains_on_bundle_and_executable(self):
        archive, sha = self.package(b"fixture", rid="osx-arm64")
        attr, value = "com.apple.quarantine", "0083;65aa5ce9;Fixture;"
        run = install.subprocess.check_output
        run(["/usr/bin/xattr", "-w", attr, value, archive])
        folder = self.home / "test.app"
        folder.mkdir()
        install.extract(archive, sha, folder, "osx-arm64")
        for item in [folder, folder / install.ENTRIES["osx-arm64"]]:
            self.assertEqual(run(["/usr/bin/xattr", "-p", attr, archive]),
                             run(["/usr/bin/xattr", "-p", attr, item]))

    def test_archive_boundaries_and_other_rid(self):
        for name in ["../outside", "a/../../outside", "C:other", "pcllf.linux", "a\\b", "file:stream"]:
            with self.subTest(name=name), self.assertRaises(ValueError):
                self.app.install(*self.package(b"A", {name: b"unexpected"}))
        self.assertFalse((self.root / "outside").exists())
        for rid in ("win-x64", "osx-arm64"):
            dest = self.home / rid
            dest.mkdir()
            install.extract(*self.package(b"fixture", rid=rid), dest, rid)
            with self.assertRaises(ValueError):
                install.inspect_tree(dest, "linux-x64")

    def test_disk_full_on_staging_and_unsafe_directory(self):
        self.app.install(*self.package(b"A"))
        second = self.package(b"B")
        with patch.object(install.shutil, "copyfileobj", side_effect=OSError(28, "fixture")):
            with self.assertRaises(OSError):
                self.app.install(*second)
        self.assert_active(b"A")
        with self.assertRaises(ValueError), install.exclusive(self.home):
            self.fail("accepted an unmanaged directory")

    @unittest.skipUnless(sys.platform == "linux", "freedesktop")
    def test_opt_in_desktop_and_preserve_unrelated_association(self):
        self.app.install(*self.package(b"A"))
        entry = install.xdg_data() / "applications" / (install.PRODUCT + ".desktop")
        self.assertFalse(entry.exists())
        with patch.object(install.subprocess, "run"):
            self.app.integrate(wayland=True)
            self.assertIn('PCLLF.Linux" --wayland %u', entry.read_text())
            self.assertIn("x-scheme-handler/pcllf-preview", entry.read_text())
            entry.write_text("other")
            with self.assertRaises(ValueError):
                self.app.integrate()
            self.app.uninstall()
            self.assertEqual("other", entry.read_text())


if __name__ == "__main__":
    unittest.main()
