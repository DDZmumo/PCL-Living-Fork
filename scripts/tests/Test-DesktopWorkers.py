#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Portable fixture, protocol and process-lifetime tests for the Windows worker smoke check."""
import asyncio
from contextlib import asynccontextmanager
import json
from pathlib import Path
import runpy
import struct
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

worker = runpy.run_path(str(Path(__file__).resolve().parents[1] / "Test-DesktopWorkers.py"))
SKIN, WALLPAPER = worker["SKIN"], worker["WALLPAPER"]
MARKERS = b"\0".join(command.encode("utf-16-le") for command in (SKIN, WALLPAPER))


class FixtureTests(unittest.TestCase):
    def test_busy_executable_does_not_hide_protocol_error(self):
        class LockedDirectory:
            def __enter__(self):
                return "."

            def __exit__(self, *exc):
                raise PermissionError("worker image still locked")

        async def stalled(exe, root):
            raise ValueError("wallpaper: first frame timed out")

        with patch.dict(worker["run_fixture"].__globals__, {"smoke": stalled}), \
                patch.object(tempfile, "TemporaryDirectory", return_value=LockedDirectory()):
            with self.assertRaisesRegex(RuntimeError, "first frame timed out.*still locked"):
                worker["run_fixture"](Path(__file__))

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.exe = self.root / "LivingPCL.exe"
        self.exe.write_bytes(b"MZ...LivingPCL.dll\0")
        self.stage = self.root / "install"

    def test_only_declared_runtime_assets_are_staged(self):
        for item in ("Extra.dll", "PCL.ini", "Core.dll", "LivingPCL.runtimeconfig.json"):
            (self.root / item).write_bytes(b"test")
        (self.root / "LivingPCL.dll").write_bytes(MARKERS)
        runtime = "runtimes/win-x64/lib/net10.0/Platform.dll"
        (self.root / runtime).parent.mkdir(parents=True)
        (self.root / runtime).write_bytes(b"platform")
        package = {"runtime": {"lib/net10.0/Core.dll": {}, "PCL.ini": {}}, "runtimeTargets": {runtime: {}}}
        deps = {"runtimeTarget": {"name": "win-x64"}, "targets": {"win-x64": {"Core": package}}}
        (self.root / "LivingPCL.deps.json").write_text(json.dumps(deps))
        worker["stage"](self.exe, self.stage)
        self.assertEqual({p.relative_to(self.stage).as_posix() for p in self.stage.rglob("*") if p.is_file()}, {
            runtime, "Core.dll", "LivingPCL.exe", "LivingPCL.dll", "LivingPCL.runtimeconfig.json", "LivingPCL.deps.json"})

    def test_bundle_does_not_pick_up_loose_files(self):
        self.exe.write_bytes(self.exe.read_bytes() + MARKERS)
        (self.root / "LivingPCL.dll").write_bytes(b"unrelated")
        worker["stage"](self.exe, self.stage)
        self.assertEqual(list(self.stage.iterdir()), [self.stage / self.exe.name])

    def test_unknown_entry_is_rejected_before_start(self):
        (self.root / "LivingPCL.dll").write_bytes(SKIN.encode("utf-16-le"))
        with self.assertRaisesRegex(ValueError, "Refusing to start"):
            worker["stage"](self.exe, self.stage)

    def test_loopback_address_is_not_a_redirect_or_an_arbitrary_url(self):
        scope = "/" + "a" * 32 + "/"
        self.assertEqual(worker["endpoint_parts"]("http://127.0.0.1:12543" + scope), (12543, scope))
        for bad in ("https://127.0.0.1:80", "http://127.0.0.1:8080@elsewhere:80", "http://localhost:80",
                    "http://127.0.0.1:65536", "http://127.0.0.1:0", "http://127.0.0.1:123/.."):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                worker["endpoint_parts"](bad + scope)

    def test_binary_writer_string_prefix_is_utf8_length(self):
        value = "壁" * 43
        self.assertEqual(worker["binary_string"](value), b"\x81\x01" + value.encode())
        self.assertEqual(worker["binary_string"]("a"), b"\x01a")

    def test_media_fixtures(self):
        clip = worker["video"]()
        self.assertEqual(clip[4:12], b"ftypmp42")
        self.assertIn(b"avc1", clip)
        self.assertNotIn(b"soun", clip)
        self.assertEqual(struct.unpack_from(">III", clip, clip.index(b"stts") + 8), (1, 2, 300))
        for height in (32, 64):
            png = worker["texture"](height, (2, 4, 6, 255))
            self.assertEqual(struct.unpack_from(">II", png, 16), (64, height))


class ProtocolTests(unittest.IsolatedAsyncioTestCase):
    async def test_skin_frames_enforce_size_and_complete_read(self):
        child = SimpleNamespace(stdout=asyncio.StreamReader())
        child.stdout.feed_data(worker["frame"]({"Id": 42}))
        self.assertEqual(await worker["read_frame"](child, 256), {"Id": 42})
        for size in (-1, 0, 257):
            child.stdout.feed_data(struct.pack("<i", size))
            with self.assertRaises(ValueError):
                await worker["read_frame"](child, 256)
        child.stdout.feed_data(b"\x02\0\0\0a")
        child.stdout.feed_eof()
        with self.assertRaises(asyncio.IncompleteReadError):
            await worker["read_frame"](child, 256)

    async def test_wallpaper_checks_ticks_pixels_and_eof(self):
        writes = []
        child = SimpleNamespace(stdout=asyncio.StreamReader(),
                                stdin=SimpleNamespace(write=writes.append, drain=lambda: asyncio.sleep(0)))
        color = worker["COLORS"][0]
        pixels = bytes((*color, 255)) * (64 * 48)
        sample = struct.pack("<iiq", 64, 48, 5_000_000)
        child.stdout.feed_data(bytes(4) + sample + struct.pack("<i", -1) + sample)
        self.assertEqual(await worker["next_frame"](child, pixels, color), 5_000_000)
        self.assertIsNone(await worker["next_frame"](child, pixels, None))
        self.assertEqual(writes, [b"\x01"] * 3)
        with self.assertRaisesRegex(ValueError, "RGB32"):
            await worker["next_frame"](child, pixels, worker["COLORS"][1])

    async def test_only_exact_worker_arguments_can_start_a_child(self):
        for bad in ("", "unknown", SKIN + " extra"):
            with self.assertRaisesRegex(ValueError, "regular desktop"):
                await worker["run_worker"]("unused", bad, ".", {}, None, 0)

    async def test_timeout_reaps_the_owned_child(self):
        children = []
        with tempfile.TemporaryDirectory() as root:
            @asynccontextmanager
            async def sleeper(command, cwd, env):
                self.assertEqual(command, ["unused", SKIN])
                async with worker["owned"]([sys.executable, "-I", "-S", "-c", "import time; time.sleep(30)"],
                                           cwd, env) as child:
                    children.append(child)
                    yield child

            with patch.dict(worker["run_worker"].__globals__, {"owned": sleeper}):
                with self.assertRaisesRegex(ValueError, "timed out"):
                    await worker["run_worker"]("unused", SKIN, root, worker["environment"](Path(root)),
                                               lambda child: asyncio.sleep(2), 0, timeout=0.1)
        self.assertIsNotNone(children[0].returncode)


if __name__ == "__main__":
    unittest.main()
