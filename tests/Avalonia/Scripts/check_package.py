#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Start the installed preview in a disposable profile on a native CI runner."""
import argparse
import ctypes as c
import filecmp
import json
import os
from pathlib import Path
import platform
import plistlib
import re
import subprocess
import sys
import tempfile
import time
from unittest.mock import patch

SOURCE = Path(__file__).resolve().parents[3] / "src/Avalonia"
sys.path.insert(0, str(SOURCE))
import install


def x11_window(pid):
    tree = subprocess.check_output(["xwininfo", "-root", "-tree"], text=True, errors="replace")
    for match in re.finditer(r'(0x[0-9a-f]+) "[^"]*PCL Living Fork[^"]*".*?(\d+)x(\d+)\+', tree, re.I):
        if int(match[2]) > 350 and int(match[3]) > 200:
            wid = match[1]
            owner = subprocess.run(["xprop", "-id", wid, "_NET_WM_PID"], capture_output=True, text=True)
            if owner.returncode == 0 and owner.stdout.rstrip().endswith("= " + str(pid)):
                return int(wid, 16)
    return None


def close_x11(wid):
    class ClientMessage(c.Structure):
        _fields_ = [("type", c.c_int), ("serial", c.c_ulong), ("send_event", c.c_int), ("display", c.c_void_p),
                    ("window", c.c_ulong), ("message_type", c.c_ulong), ("format", c.c_int), ("data", c.c_long * 5),
                    ("padding", c.c_long * 24)]

    x = c.CDLL("libX11.so.6")
    x.XOpenDisplay.argtypes, x.XOpenDisplay.restype = [c.c_char_p], c.c_void_p
    x.XInternAtom.argtypes, x.XInternAtom.restype = [c.c_void_p, c.c_char_p, c.c_int], c.c_ulong
    x.XSendEvent.argtypes = [c.c_void_p, c.c_ulong, c.c_int, c.c_long, c.POINTER(ClientMessage)]
    x.XCloseDisplay.argtypes = [c.c_void_p]
    display = x.XOpenDisplay(None)
    if not display:
        raise RuntimeError("cannot open X display")
    try:
        event = ClientMessage(type=33, display=display, window=wid,
                              message_type=x.XInternAtom(display, b"WM_PROTOCOLS", 0), format=32)
        event.data[0] = x.XInternAtom(display, b"WM_DELETE_WINDOW", 0)
        if not x.XSendEvent(display, wid, 0, 0, c.byref(event)):
            raise RuntimeError("WM_DELETE_WINDOW was not sent")
    finally:
        x.XCloseDisplay(display)


def mac_windows():
    # Public CoreGraphics window metadata only. No screen capture or accessibility permission.
    cg = c.CDLL("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")
    cf = c.CDLL("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")
    ptr = c.c_void_p
    cg.CGWindowListCopyWindowInfo.argtypes, cg.CGWindowListCopyWindowInfo.restype = [c.c_uint32, c.c_uint32], ptr
    cf.CFPropertyListCreateData.argtypes = [ptr, ptr, c.c_long, c.c_long, ptr]
    cf.CFPropertyListCreateData.restype = ptr
    cf.CFRelease.argtypes = [ptr]
    cf.CFDataGetBytePtr.argtypes, cf.CFDataGetBytePtr.restype = [ptr], ptr
    cf.CFDataGetLength.argtypes, cf.CFDataGetLength.restype = [ptr], c.c_long
    info = cg.CGWindowListCopyWindowInfo(1, 0)
    if not info:
        raise RuntimeError("no active macOS WindowServer")
    try:
        data = cf.CFPropertyListCreateData(None, info, 200, 0, None)
        if not data:
            raise RuntimeError("unavailable window metadata")
        try:
            entries = plistlib.loads(c.string_at(cf.CFDataGetBytePtr(data), cf.CFDataGetLength(data)))
        finally:
            cf.CFRelease(data)
    finally:
        cf.CFRelease(info)
    for entry in entries:
        bounds = entry.get("kCGWindowBounds", {})
        if bounds.get("Width", 0) > 350 and bounds.get("Height", 0) > 200:
            yield entry["kCGWindowOwnerPID"], entry["kCGWindowNumber"]


def mac_window(pid):
    return next((wid for owner, wid in mac_windows() if owner == pid), None)


def mac_executable(pid):
    proc = c.CDLL("/usr/lib/libproc.dylib")
    proc.proc_pidpath.argtypes = [c.c_int, c.c_void_p, c.c_uint32]
    path = c.create_string_buffer(4096)
    if proc.proc_pidpath(pid, path, len(path)) > 0:
        return Path(os.fsdecode(path.value)).resolve()
    return None


def check_launch_services(exe, profile):
    # Same bundle registration and startup path as opening the .app. Only
    # terminate a window owned by this unique temporary executable.
    bundle = exe.parents[2]
    if bundle.suffix != ".app":
        raise ValueError("expected an installed Finder application")
    setting = "PCLLF_PREVIEW_HOME=" + str(profile)
    with subprocess.Popen(["/usr/bin/open", "-n", "-W", "--env", setting, bundle]) as opener:
        pid = None
        try:
            deadline = time.monotonic() + 45
            while time.monotonic() < deadline and opener.poll() is None:
                pid = next((p for p, _ in mac_windows() if mac_executable(p) == exe.resolve()), None)
                if pid is not None:
                    break
                time.sleep(.25)
            if pid is None:
                raise TimeoutError("no visible preview after Launch Services open")
            result = subprocess.run([exe, "pcllf-preview://open/instances"], cwd=exe.parent, timeout=15,
                                    env={**os.environ, "PCLLF_PREVIEW_HOME": str(profile)}, capture_output=True)
            if result.returncode != 2 or result.stderr or not mac_window(pid):
                raise RuntimeError("terminal activation did not reach the Launch Services instance")
            close_mac(pid)
            if opener.wait(timeout=25) or mac_executable(pid) == exe.resolve():
                raise RuntimeError("Launch Services application failed to quit")
        finally:
            if opener.poll() is None:
                if pid is not None and mac_executable(pid) == exe.resolve():
                    os.kill(pid, 15)
                opener.kill()
    print("PASS Launch Services .app, same-profile terminal activation and quit", flush=True)


def close_mac(pid):
    # Ask only our own process to quit via NSRunningApplication, without Apple Events.
    c.CDLL("/System/Library/Frameworks/AppKit.framework/AppKit")
    objc = c.CDLL("/usr/lib/libobjc.A.dylib")
    ptr = c.c_void_p
    objc.objc_getClass.argtypes, objc.objc_getClass.restype = [c.c_char_p], ptr
    objc.sel_registerName.argtypes, objc.sel_registerName.restype = [c.c_char_p], ptr
    lookup = c.CFUNCTYPE(ptr, ptr, ptr, c.c_int)(("objc_msgSend", objc))
    terminate = c.CFUNCTYPE(c.c_bool, ptr, ptr)(("objc_msgSend", objc))
    app = lookup(objc.objc_getClass(b"NSRunningApplication"),
                 objc.sel_registerName(b"runningApplicationWithProcessIdentifier:"), pid)
    if not app or not terminate(app, objc.sel_registerName(b"terminate")):
        raise RuntimeError("macOS declined a normal application quit")


def check_start(exe, profile, rid, root, *, bundled=True, delivery=None, while_open=None):
    mac = rid == "osx-arm64"
    windows = rid == "win-x64"
    if windows:
        from Windows import package_window as win
        observe = win.window
    else:
        observe = mac_window if mac else x11_window
    env = {**os.environ, "PCLLF_PREVIEW_HOME": str(profile), "LIBGL_ALWAYS_SOFTWARE": "1"}
    if bundled:
        # The apphost should resolve its own hostfxr even without an advertised SDK.
        for key in list(env):
            if key.startswith("DOTNET_ROOT"):
                env.pop(key)
        env["DOTNET_MULTILEVEL_LOOKUP"] = "0"
    env.pop("WAYLAND_DISPLAY", None)
    args = [exe] if mac else [exe, "--software"]
    with subprocess.Popen(args, cwd=exe.parent, env=env) as app:
        try:
            deadline = time.monotonic() + 45
            previous = None
            while time.monotonic() < deadline:
                if app.poll() is not None:
                    raise RuntimeError(f"preview exited before a window appeared ({app.returncode})")
                current = observe(app.pid)
                if current and current == previous:
                    break
                previous = current
                time.sleep(.25)
            else:
                raise TimeoutError("no stable desktop window")
            if windows:
                win.check_runtime(app.pid, exe, bundled)
                if delivery:
                    time.sleep(1)
                    win.check_delivery(current, delivery)
                win.iconic(current, True)
            if while_open is not None:
                while_open()
                if app.poll() is not None:
                    raise RuntimeError("second exported app displaced its neighbor")
            if root is not None:
                try:
                    with install.exclusive(root):
                        raise RuntimeError("installer obtained write access while the app was running")
                except PermissionError:
                    print("PASS installation in use, writes excluded")
            for route in ("help", "home"):
                other = subprocess.run([exe, "pcllf-preview://open/" + route], env=env, cwd=exe.parent,
                                       capture_output=True, timeout=10)
                if other.returncode != 2 or other.stderr or app.poll() is not None:
                    raise RuntimeError(f"activation failed ({other.returncode}, {other.stderr[:256]!r})")
                if windows:
                    win.iconic(current, False)
            if windows:
                win.close(current)
            elif mac:
                close_mac(app.pid)
            else:
                close_x11(current)
                if delivery:
                    # The first window close dismisses a pending pack confirmation.
                    for _ in range(3):
                        try:
                            app.wait(timeout=1.5)
                            break
                        except subprocess.TimeoutExpired:
                            if observe(app.pid) == current:
                                close_x11(current)
            if app.wait(timeout=25) != 0:
                raise RuntimeError(f"abnormal close ({app.returncode})")
        finally:
            if app.poll() is None:
                app.kill()
                app.wait(timeout=10)
    print("PASS native desktop window, two external activations and normal quit", flush=True)


def check_bundles(directory, payload, rid):
    export = directory / "三种交付"
    export.mkdir()
    backend = SOURCE.parents[1] / "tests/Avalonia/Backend"
    profile = directory / "随包测试"
    config = profile / "config"
    config.mkdir(parents=True)
    sentinel = config / "workspace.json"
    sentinel.write_bytes(b"ordinary profile")
    env = {**os.environ, "PCLLF_TEST_PAYLOAD": str(payload), "PCLLF_TEST_BUNDLES": str(export),
           "PCLLF_PREVIEW_HOME": str(directory / "export-profile")}
    subprocess.run(["dotnet", "test", backend, "-c", "Release", "--no-build",
                    "--filter", "FullyQualifiedName~ExportInstalledPreviewInAllThreeModes"],
                   check=True, timeout=150, env=env)
    if not (export / "Content.zip").is_file():
        raise RuntimeError("missing content-only export")
    # Cancelling preparation is deliberately read-only. A Windows mutex
    # does not create a profile folder. Prove isolation by overlapping owners.
    def host(folder):
        root = export / folder / "PCLLF"
        if rid == "osx-arm64":
            app = root / "PCL Living Fork Pack.app"
            original = payload.parents[1]
            for item in original.rglob("*"):
                if item.is_file() and not filecmp.cmp(item, app / item.relative_to(original), shallow=False):
                    raise RuntimeError(f"unexpected modification to {item.name}")
            root = app
        exe = root / install.ENTRIES[rid]
        if not os.access(exe, os.X_OK):
            raise RuntimeError("missing execute bit on exported app")
        return exe

    def restricted():
        check_start(host("Restricted"), profile, rid, None, delivery="整合包模式")

    check_start(host("Launcher"), profile, rid, None, delivery="随包启动器", while_open=restricted)
    if rid != "win-x64" and len(list(config.glob("Bundles/*/.preview-session"))) != 2:
        raise RuntimeError("expected two independent pack session directories")
    if sentinel.read_bytes() != b"ordinary profile" or any(config.glob("Bundles/*/bundle-state.json")):
        raise RuntimeError("cancelled preparation touched the ordinary profile or published bundle state")
    print("PASS three formats, two unpacked hosts and independent profiles", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=list(install.ENTRIES))
    parser.add_argument("--bundles", action="store_true", help="Exercise the installed standalone payload")
    parser.add_argument("--skin", action="store_true", help="Check the installed offline appearance worker with a local JDK 21")
    args = parser.parse_args()
    if install.target() != args.rid:
        raise ValueError("must run on the actual target OS and architecture")
    mac = args.rid == "osx-arm64"
    print(platform.platform(), platform.machine(), args.rid, flush=True)
    artifacts = SOURCE / "artifacts"
    def archive(name, suffix=""):
        sums = artifacts / ("SHA256SUMS-" + args.rid + suffix)
        digest = dict(reversed(line.split()) for line in sums.read_text("ascii").splitlines())[name]
        inventory = json.loads((artifacts / (name + ".dependencies.json")).read_text(encoding="utf-8"))
        libraries = {item["name"]: item for item in inventory["libraries"]}
        if (inventory["archive"] != name or inventory["rid"] != args.rid or inventory["archiveSha256"] != digest or
                not all(row["notices"] and row["version"] for row in libraries.values()) or
                not {"Avalonia", "SkiaSharp", "HarfBuzzSharp", "PCLCS", "NAudio"} <= libraries.keys()):
            raise ValueError("stale or incomplete runtime dependency inventory")
        print(f"{name}: SDK {inventory['sdk']}, {len(libraries)} runtime components, "
              f"{len(inventory['openEvidence'])} open repository evidence items", flush=True)
        return artifacts / name, digest

    windows = args.rid == "win-x64"
    if mac:
        package = archive("PCLLF-osx-arm64-preview-app.tar.gz", "-app")
    elif windows:
        package = archive("PCLLF-win-x64-preview-standalone.zip", "-standalone")
    else:
        package = archive("PCLLF-linux-x64.tar.gz")
    with tempfile.TemporaryDirectory(prefix="LF-") as scratch:
        directory = Path(scratch).resolve()
        root = directory / "预览 应用"
        profile = directory / "user"
        profile.mkdir()
        sentinel = profile / "keep"
        sentinel.write_bytes(b"preserved")
        with patch.dict(os.environ, XDG_DATA_HOME=str(directory / "data")):
            if windows:
                framework = archive("PCLLF-win-x64-preview.zip")
                with install.exclusive(root):
                    app = install.Installation(root, args.rid)
                    app.install(*framework)
                    app.verify()
                check_start(app.current / install.ENTRIES[args.rid], profile, args.rid, root, bundled=False)
            with install.exclusive(root):
                app = install.Installation(root, args.rid)
                app.install(*package)
                app.verify()
                exe = app.current / install.ENTRIES[args.rid]
                if not os.access(exe, os.X_OK):
                    raise RuntimeError("missing execute bit")
                if mac:
                    subprocess.run(["/usr/bin/plutil", "-lint", app.current / "Contents/Info.plist"], check=True)
                elif not windows:
                    app.integrate()
            if args.skin:
                java = Path(os.environ["JAVA_HOME"]) / "bin" / ("java.exe" if windows else "java")
                env = {**os.environ, "PCLLF_TEST_SKIN_HOST": str(exe), "PCLLF_PREVIEW_HOME": str(profile),
                       "PCLLF_MMC_TEST_JAVA": str(java.resolve(strict=True))}
                subprocess.run(["dotnet", "test", str(SOURCE.parents[1] / "tests/Avalonia/Backend"), "-c", "Release",
                                "--no-build", "--filter", "FullyQualifiedName~InstalledWorker",
                                "--logger", "console;verbosity=normal"], check=True, timeout=120, env=env)
            check_start(exe, profile, args.rid, root)
            if args.bundles:
                check_bundles(directory, exe.parent, args.rid)
            if mac:
                check_launch_services(exe, profile)
            if windows:
                with install.exclusive(root):
                    app = install.Installation(root, args.rid)
                    if app.state["previous"] != framework[1]:
                        raise RuntimeError("previous package not preserved")
                    app.activate(app.state["previous"])
                    app.verify()
                check_start(exe, profile, args.rid, root, bundled=False)
            with install.exclusive(root):
                app = install.Installation(root, args.rid)
                app.verify()
                app.uninstall()
                if exe.exists() or sentinel.read_bytes() != b"preserved":
                    raise RuntimeError("uninstall did not preserve the profile")
    print("PASS native install, integrity check and uninstall with profile retained")


if __name__ == "__main__":
    main()
