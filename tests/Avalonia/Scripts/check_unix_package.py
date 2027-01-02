#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Start the installed, self-contained preview in a disposable profile on a native CI runner."""
import argparse
import ctypes as c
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
    for match in re.finditer(r'(0x[0-9a-f]+) "PCL Living Fork[^"]*".*?(\d+)x(\d+)\+', tree, re.I):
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


def mac_window(pid):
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
        if entry.get("kCGWindowOwnerPID") == pid and bounds.get("Width", 0) > 350 and bounds.get("Height", 0) > 200:
            return entry["kCGWindowNumber"]
    return None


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


def check_start(exe, profile, mac):
    env = {**os.environ, "PCLLF_PREVIEW_HOME": str(profile), "LIBGL_ALWAYS_SOFTWARE": "1"}
    env.pop("DOTNET_ROOT", None)
    env.pop("WAYLAND_DISPLAY", None)
    args = [exe] if mac else [exe, "--software"]
    with subprocess.Popen(args, cwd=exe.parent, env=env) as app:
        try:
            deadline = time.monotonic() + 45
            previous = None
            while time.monotonic() < deadline:
                if app.poll() is not None:
                    raise RuntimeError(f"preview exited before a window appeared ({app.returncode})")
                current = (mac_window if mac else x11_window)(app.pid)
                if current and current == previous:
                    break
                previous = current
                time.sleep(.25)
            else:
                raise TimeoutError("no stable desktop window")
            for route in ("help", "home"):
                other = subprocess.run([exe, "pcllf-preview://open/" + route], env=env, cwd=exe.parent,
                                       capture_output=True, timeout=10)
                if other.returncode != 2 or other.stderr or app.poll() is not None:
                    raise RuntimeError(f"activation failed ({other.returncode}, {other.stderr[:256]!r})")
            if mac:
                close_mac(app.pid)
            else:
                close_x11(current)
            if app.wait(timeout=25) != 0:
                raise RuntimeError(f"abnormal close ({app.returncode})")
        finally:
            if app.poll() is None:
                app.kill()
                app.wait(timeout=10)
    print("PASS native desktop window, two external activations and normal quit", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=["linux-x64", "osx-arm64"])
    args = parser.parse_args()
    if install.target() != args.rid:
        raise ValueError("must run on the actual target OS and architecture")
    mac = args.rid == "osx-arm64"
    print(platform.platform(), platform.machine(), args.rid, flush=True)
    artifacts = SOURCE / "artifacts"
    name = "PCLLF-osx-arm64-preview-app.tar.gz" if mac else "PCLLF-linux-x64.tar.gz"
    sums = artifacts / ("SHA256SUMS-" + args.rid + ("-app" if mac else ""))
    digest = dict(reversed(line.split()) for line in sums.read_text("ascii").splitlines())[name]
    with tempfile.TemporaryDirectory(prefix="LF-") as scratch:
        directory = Path(scratch).resolve()
        root = directory / "预览 应用"
        profile = directory / "user"
        profile.mkdir()
        sentinel = profile / "keep"
        sentinel.write_bytes(b"preserved")
        with patch.dict(os.environ, XDG_DATA_HOME=str(directory / "data")), install.exclusive(root):
            app = install.Installation(root, args.rid)
            app.install(artifacts / name, digest)
            app.verify()
            exe = app.current / install.ENTRIES[args.rid]
            if not os.access(exe, os.X_OK):
                raise RuntimeError("missing execute bit")
            if mac:
                subprocess.run(["/usr/bin/plutil", "-lint", app.current / "Contents/Info.plist"], check=True)
            else:
                app.integrate()
            check_start(exe, profile, mac)
            app.verify()
            app.uninstall()
            if exe.exists() or sentinel.read_bytes() != b"preserved":
                raise RuntimeError("uninstall did not preserve the profile")
    print("PASS native install, integrity check and uninstall with profile retained")


if __name__ == "__main__":
    main()
