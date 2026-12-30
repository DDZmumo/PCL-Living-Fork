#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Exercise the two binary worker protocols through a published Windows LivingPCL.exe."""
import argparse
import asyncio
import base64
from contextlib import asynccontextmanager, suppress
import ctypes
from ctypes import wintypes
import hashlib
import http.client
import json
import mmap
import os
from pathlib import Path
import re
import shutil
import socket
import struct
import subprocess
import sys
import tempfile
import uuid
import zlib

WALLPAPER = "--lf-wallpaper-reader"
SKIN = "--local-skin-service"
WIDTH, HEIGHT = 64, 48
COLORS = ((26, 23, 193), (203, 99, 38))  # Decoded BGR


def require(condition, message):
    if not condition:
        raise ValueError(message)


def stage(exe, folder):
    """Copy only the apphost and declared runtime inputs. Never walk an installation."""
    folder.mkdir()
    require(exe.name.lower() == "livingpcl.exe" and exe.is_file(), "Expected a published LivingPCL.exe")

    def copy(name):
        path = Path(name)
        require(not path.anchor and ".." not in path.parts and ":" not in name and
                (path.name == name or path.parts[0] == "runtimes"), "Invalid runtime file name")
        file = exe.parent / path
        require(file.resolve().is_relative_to(exe.parent) and file.is_file(), f"Missing or external runtime file {name}")
        target = folder / path
        target.parent.mkdir(parents=True, exist_ok=True)
        return Path(shutil.copyfile(file, target))

    host = copy(exe.name)
    commands = [arg.encode("utf-16-le") for arg in (WALLPAPER, SKIN)]
    with host.open("rb") as stream, mmap.mmap(stream.fileno(), 0, access=mmap.ACCESS_READ) as image:
        require(image[:2] == b"MZ" and image.find(b"LivingPCL.dll\0") >= 0, "Unexpected Windows apphost")
        if all(image.find(marker) >= 0 for marker in commands):
            return host  # Published uncompressed single-file bundle.
    entry = copy("LivingPCL.dll").read_bytes()
    require(all(marker in entry for marker in commands), "Host lacks the two worker commands. Refusing to start it.")
    copy("LivingPCL.runtimeconfig.json")
    deps = json.loads(copy("LivingPCL.deps.json").read_bytes())
    target = deps["targets"][deps["runtimeTarget"]["name"]]
    libraries = {Path(asset).name for package in target.values() for kind in ("runtime", "native")
                 for asset in package.get(kind, {}) if asset.lower().endswith(".dll")}
    # A build without a RuntimeIdentifier keeps platform-specific assets under runtimes/.
    libraries.update(asset for package in target.values() for asset in package.get("runtimeTargets", {})
                     if asset.startswith("runtimes/win") and asset.lower().endswith(".dll"))
    for library in sorted(libraries - {"LivingPCL.dll"}):
        copy(library)
    return host


def environment(root):
    keys = {"systemroot", "systemdrive", "windir", "comspec", "programfiles", "programfiles(x86)",
            "programw6432", "processor_architecture", "number_of_processors", "path"}
    env = {k: v for k, v in os.environ.items() if k.lower() in keys or k.lower().startswith("dotnet_root")}
    for folder, names in {
        "home": ("USERPROFILE", "HOME", "DOTNET_CLI_HOME"),
        "roaming": ("APPDATA",), "local": ("LOCALAPPDATA",),
        "scratch": ("TEMP", "TMP", "TMPDIR"), "bundle": ("DOTNET_BUNDLE_EXTRACT_BASE_DIR",),
    }.items():
        (root / folder).mkdir()
        env.update({name: str(root / folder) for name in names})
    env.update(DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_EnableDiagnostics="0")
    return env


def snapshot(root):
    return {p.relative_to(root): (p.stat().st_size, p.stat().st_mtime_ns)
            for folder in ("install", "cwd", "home", "local", "roaming")
            for p in (root / folder).rglob("*")}


def process_ticks(pid):
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.OpenProcess.restype = wintypes.HANDLE
    handle = kernel.OpenProcess(0x1000, False, pid)  # PROCESS_QUERY_LIMITED_INFORMATION
    if not handle:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        values = [ctypes.c_uint64() for _ in range(4)]
        if not kernel.GetProcessTimes(wintypes.HANDLE(handle), *(ctypes.byref(t) for t in values)):
            raise ctypes.WinError(ctypes.get_last_error())
        # Windows FILETIME and .NET DateTime ticks use different epochs, both in 100 ns.
        return values[0].value + 504911232000000000
    finally:
        kernel.CloseHandle(wintypes.HANDLE(handle))


async def watch_windows(child):
    user = ctypes.WinDLL("user32", use_last_error=True)
    visible = []

    @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def visit(hwnd, unused):
        pid = wintypes.DWORD()
        user.GetWindowThreadProcessId(wintypes.HWND(hwnd), ctypes.byref(pid))
        if pid.value == child.pid and user.IsWindowVisible(wintypes.HWND(hwnd)):
            visible.append(hwnd)
        return True

    while child.returncode is None:
        if not user.EnumWindows(visit, 0):
            raise ctypes.WinError(ctypes.get_last_error())
        if visible:
            raise RuntimeError(f"Worker PID {child.pid} displayed a window")
        await asyncio.sleep(0.025)


@asynccontextmanager
async def owned(command, cwd, env):
    child = await asyncio.create_subprocess_exec(
        *command, cwd=cwd, env=env,
        stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE,
        creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0)
    try:
        yield child
    finally:
        original = sys.exc_info()[1]
        try:
            if child.returncode is None:
                with suppress(ProcessLookupError):
                    child.kill()
            child.stdin.close()
            await asyncio.wait_for(child.wait(), timeout=5)
        except (OSError, asyncio.TimeoutError) as cleanup:
            if original is None:
                raise
            raise RuntimeError(f"{original} (worker {child.pid} cleanup: {cleanup!r})") from original


async def run_worker(exe, command, cwd, env, protocol, expected, timeout=40):
    require(command in (WALLPAPER, SKIN), "Refusing to start the regular desktop application")

    async def exchange(child):
        await protocol(child)
        child.stdin.close()
        require(not await child.stdout.read(1), f"{command} wrote unexpected trailing output")
        status = await child.wait()
        require(status == expected, f"{command} exited {status}, expected {expected}")

    async def quiet(child):
        require(not await child.stderr.read(1), f"{command} wrote to stderr")

    async with owned([exe, command], cwd, env) as child:
        tasks = [asyncio.create_task(exchange(child)), asyncio.create_task(quiet(child))]
        if os.name == "nt":
            tasks.append(asyncio.create_task(watch_windows(child)))
        try:
            await asyncio.wait_for(asyncio.gather(*tasks), timeout=timeout)
        except asyncio.IncompleteReadError as error:
            cause = " Check Windows Media Foundation H.264 support." if command == WALLPAPER else ""
            raise ValueError(f"{command} closed stdout before its expected reply.{cause}") from error
        except asyncio.TimeoutError as error:
            raise ValueError(f"{command} timed out during {protocol.__name__}") from error
        finally:
            for task in tasks:
                task.cancel()
            await asyncio.gather(*tasks, return_exceptions=True)


async def send(child, data):
    child.stdin.write(data)
    await child.stdin.drain()


def binary_string(text):
    data = text.encode("utf-8")
    n, header = len(data), bytearray()
    while n >= 128:
        header.append((n & 127) | 128)
        n >>= 7
    return bytes(header) + bytes([n]) + data


def video():
    # Original silent MP4 fixture. AVAssetWriter encoded two 64x48 solid BGRA
    # buffers (24,40,210,255) and (210,100,32,255) at 2 fps with H.264 Baseline,
    # all key frames, no reordering. Timestamps in headers and encoder SEI removed.
    return base64.b64decode(
        "AAAAHGZ0eXBtcDQyAAAAAWlzb21tcDQxbXA0MgAAAAFtZGF0AAAAAAAAAIkAAAA5JbggHiIkUAAQn44AAgHxwABB0vvvnxQABCej"
        "gACAdHAAEHW+++uuuunrrrrrrrp66666666euuvAAAAAOCW4EAPiMUAAQO44AAgXRwABARvvvnxQABA6jgACBfHAAEBC+++uuuun"
        "rrrrrrrp66666666euuvAAACqm1vb3YAAABsbXZoZAAAAAAAAAAAAAAAAAAAAlgAAAJYAAEAAAEAAAAAAAAAAAAAAAABAAAAAAAA"
        "AAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIAAAI2dHJhawAAAFx0a2hkAAAA"
        "AQAAAAAAAAAAAAAAAQAAAAAAAAJYAAAAAAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAQAAAAABA"
        "AAAAMAAAAAAAJGVkdHMAAAAcZWxzdAAAAAAAAAABAAACWAAAAAAAAQAAAAABrm1kaWEAAAAgbWRoZAAAAAAAAAAAAAAAAAAAAlgA"
        "AAJYVcQAAAAAADFoZGxyAAAAAAAAAAB2aWRlAAAAAAAAAAAAAAAAQ29yZSBNZWRpYSBWaWRlbwAAAAFVbWluZgAAABR2bWhkAAAA"
        "AQAAAAAAAAAAAAAAJGRpbmYAAAAcZHJlZgAAAAAAAAABAAAADHVybCAAAAABAAABFXN0YmwAAACbc3RzZAAAAAAAAAABAAAAi2F2"
        "YzEAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAAAQAAwAEgAAABIAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"
        "AAAY//8AAAAhYXZjQwFCAAr/4QAKJ0IACquEE8EMSgEABCjOPIAAAAAKZmllbAEAAAAACmNocm0AAAAAABhzdHRzAAAAAAAAAAEA"
        "AAACAAABLAAAAA5zZHRwAAAAACAgAAAAHHN0c2MAAAAAAAAAAQAAAAEAAAACAAAAAQAAABxzdHN6AAAAAAAAAAAAAAACAAAAPQAA"
        "ADwAAAAUc3RjbwAAAAAAAAABAAAALA==", validate=True)


async def next_frame(child, buffer, color):
    for _ in range(8):
        await send(child, b"\x01")
        width, = struct.unpack("<i", await child.stdout.readexactly(4))
        if width == 0:  # Media Foundation stream tick
            continue
        if color is None:
            require(width == -1, "Wallpaper worker omitted end-of-stream")
            return None
        require(width == WIDTH, f"Unexpected frame width {width}")
        height, stamp = struct.unpack("<iq", await child.stdout.readexactly(12))
        require(height == HEIGHT and stamp >= 0, "Unexpected wallpaper dimensions or timestamp")
        sample = buffer[2 * WIDTH * HEIGHT:2 * WIDTH * HEIGHT + 3]
        require(len(sample) == 3 and all(abs(c - value) < 32 for c, value in zip(color, sample)),
                "Unexpected shared RGB32 frame")
        return stamp
    raise ValueError("Wallpaper worker returned only stream ticks")


async def wallpaper(exe, cwd, env):
    missing = binary_string(str(cwd / "never-created.mp4"))
    await run_worker(exe, WALLPAPER, cwd, env, lambda child: send(child, missing), 0)
    await run_worker(exe, WALLPAPER, cwd, env, lambda child: send(child, b"\x80"), 1)

    async def decode(child):
        token = uuid.uuid4()
        with mmap.mmap(-1, 1920 * 1080 * 4, tagname="Local\\PCLLF-Wallpaper-" + token.hex) as buffer:
            header = binary_string(str(cwd / "视频 sample.mp4")) + struct.pack("<dd", WIDTH, HEIGHT) + token.bytes_le
            await send(child, header)
            first = await next_frame(child, buffer, COLORS[0])
            # The decoder deadline covers native operations, never a paused client.
            await asyncio.sleep(4.5)
            require(child.returncode is None, "A paused wallpaper reader expired between frame requests")
            second = await next_frame(child, buffer, COLORS[1])
            require(first == 0 and second == 5_000_000, "Incorrect 100 ns wallpaper timestamps")
            await next_frame(child, buffer, None)
            await send(child, b"\x02" + struct.pack("<q", 0))
            require(await next_frame(child, buffer, COLORS[0]) == first, "Wallpaper seek did not restart the clip")
    await run_worker(exe, WALLPAPER, cwd, env, decode, 0)


def texture(height, rgba):
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))
    info = struct.pack(">IIBBBBB", 64, height, 8, 6, 0, 0, 0)
    data = zlib.compress((b"\0" + bytes(rgba) * 64) * height)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", info) + chunk(b"IDAT", data) + chunk(b"IEND", b"")


def frame(value):
    data = json.dumps(value, separators=(",", ":")).encode()
    return struct.pack("<i", len(data)) + data


async def read_frame(child, limit):
    length, = struct.unpack("<i", await child.stdout.readexactly(4))
    require(0 < length <= limit, f"Unexpected skin worker frame size {length}")
    return json.loads(await child.stdout.readexactly(length))


def endpoint_parts(address):
    match = re.fullmatch(r"http://127\.0\.0\.1:([0-9]{1,5})(/[0-9a-f]{32}/)", address)
    require(match and 0 < int(match[1]) < 65536, "Worker returned an invalid loopback address")
    return int(match[1]), match[2]


def verify_skin(endpoint, player, profile_id, skin, cape):
    port, scope = endpoint_parts(endpoint["Address"])

    def request(path, status=200, kind="application/json"):
        # Only connect to the literal loopback address. Never follow a URL or a redirect from the response.
        connection = http.client.HTTPConnection("127.0.0.1", port, timeout=3)
        try:
            connection.request("GET", path)
            response = connection.getresponse()
            require(response.status == status, f"Skin service returned HTTP {response.status}, expected {status}")
            require(response.getheader("Content-Type", "").split(";")[0] == kind, "Unexpected skin content type")
            require(response.getheader("Cache-Control") == "no-store", "Profile response must not be cached")
            data = response.read(32769)
            require(len(data) <= 32768, "Oversized skin fixture response")
            return data
        finally:
            connection.close()

    metadata = request(scope)
    require(metadata == endpoint["Metadata"].encode(), "HTTP and pipe metadata differ")
    public = json.loads(metadata)
    require(public["skinDomains"] == ["127.0.0.1"] and public["signaturePublickey"].startswith("-----BEGIN PUBLIC KEY-----"),
            "Unexpected skin metadata")
    route = scope + "sessionserver/session/minecraft/profile/"
    profile = json.loads(request(route + profile_id.hex + "?unsigned=false"))
    require(profile["name"] == player and profile["id"] == profile_id.hex, "Incorrect skin profile")
    prop, = profile["properties"]
    require(prop["name"] == "textures" and base64.b64decode(prop["signature"], validate=True),
            "Texture property is missing its signature")
    decoded = json.loads(base64.b64decode(prop["value"], validate=True))
    require(decoded["profileId"] == profile_id.hex and decoded["profileName"] == player, "Incorrect texture identity")
    textures = decoded["textures"]
    require(textures["SKIN"]["metadata"]["model"] == "slim", "Skin model was lost")
    for kind, png in [("SKIN", skin), ("CAPE", cape)]:
        path = "textures/" + hashlib.sha256(png).hexdigest()
        require(textures[kind]["url"] == endpoint["Address"] + path, f"Incorrect {kind} URL or digest")
        require(request(scope + path, kind="image/png") == png, f"Incorrect {kind} payload")
    require(not request(route + uuid.uuid4().hex, 204) and not request("/", 404), "Unassigned profile or scope was served")


def check_stopped(port):
    try:
        with socket.create_connection(("127.0.0.1", port), timeout=5):
            raise ValueError("Skin service is still accepting connections after the game exited")
    except ConnectionRefusedError:
        pass


async def skin_service(exe, cwd, env):
    await run_worker(exe, SKIN, cwd, env, lambda child: send(child, struct.pack("<i", 12 * 1024 * 1024 + 1)), 1)
    player, profile = "LFWorker", uuid.uuid4()
    skin = texture(64, (226, 75, 52, 255))
    cape = texture(32, (53, 160, 228, 255))
    launch = frame({"Player": player, "ProfileId": str(profile),
                    "Textures": {"Skin": {"Png": base64.b64encode(skin).decode(), "Model": 1},
                                 "Cape": base64.b64encode(cape).decode()}})
    # A private helper stands in for the game. The test owns both ends of its lifetime.
    async with owned([sys.executable, "-I", "-S", "-c", "import sys; sys.stdin.buffer.read()"], cwd, env) as game:
        ticks = process_ticks(game.pid)

        async def attach(child, start):
            await send(child, launch)
            endpoint = await read_frame(child, 16384)
            endpoint_parts(endpoint["Address"])
            await send(child, frame({"Id": game.pid, "StartUtcTicks": start}))
            return endpoint

        async def healthy(child):
            endpoint = await attach(child, ticks)
            require(await read_frame(child, 32) is True, "Skin service did not acknowledge the game")
            child.stdin.close()  # The launcher has released the service. Only the game keeps it alive.
            await asyncio.to_thread(verify_skin, endpoint, player, profile, skin, cape)
            require(child.returncode is None and game.returncode is None, "Skin worker or game helper exited early")
            game.stdin.close()
            require(await asyncio.wait_for(game.wait(), 5) == 0, "Game helper failed")
            await asyncio.wait_for(child.wait(), 5)
            port, _ = endpoint_parts(endpoint["Address"])
            await asyncio.to_thread(check_stopped, port)

        await run_worker(exe, SKIN, cwd, env, lambda child: attach(child, ticks - 1), 1)
        await run_worker(exe, SKIN, cwd, env, healthy, 0)


async def smoke(exe, root):
    host = stage(exe, root / "install")
    env = environment(root)
    cwd = root / "cwd"
    cwd.mkdir()
    (cwd / "视频 sample.mp4").write_bytes(video())
    before, errors = snapshot(root), []
    for check in (skin_service, wallpaper):
        try:
            await check(host, cwd, env)
        except (OSError, ValueError, KeyError, TypeError, EOFError, asyncio.TimeoutError, http.client.HTTPException) as error:
            errors.append(f"{check.__name__}: {type(error).__name__} {error}")
            continue
        finally:
            after = snapshot(root)
            changes = [str(p) for p in before.keys() | after.keys() if before.get(p) != after.get(p)]
            require(not changes, f"{check.__name__} changed the install, working directory or profile: {changes[:5]}")
        print(f"PASS {check.__name__} binary protocol, lifetime and no observed UI or profile changes", flush=True)
    require(not errors, "\n".join(errors))


def run_fixture(executable):
    # Windows can keep an EXE locked after a decoder timeout. Preserve the phase
    # that failed instead of reporting just the secondary directory cleanup error.
    original = None
    try:
        with tempfile.TemporaryDirectory(prefix="lf-workers-") as tmp:
            try:
                asyncio.run(smoke(executable, Path(tmp).resolve()))
            except Exception as error:
                original = error
                raise
    except OSError as cleanup:
        if original is None or cleanup is original:
            raise
        raise RuntimeError(f"{original} (temporary directory cleanup: {cleanup})") from original


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("executable", type=Path, metavar="LivingPCL.exe")
    args = parser.parse_args()
    if os.name != "nt":
        parser.error("A Windows runner is required for the actual EXE and Media Foundation checks")
    run_fixture(args.executable.resolve(strict=True))


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, TypeError, RuntimeError) as error:
        sys.exit(f"FAIL desktop workers: {type(error).__name__} {error}")
