# SPDX-License-Identifier: MPL-2.0
"""Observe only our own test host's Win32 window and native runtime modules."""
import ctypes as c
from ctypes import wintypes as w
from pathlib import Path
import time


user = c.WinDLL("user32", use_last_error=True)
kernel = c.WinDLL("kernel32", use_last_error=True)
enumerate_window = c.WINFUNCTYPE(w.BOOL, w.HWND, w.LPARAM)
user.EnumWindows.argtypes = [enumerate_window, w.LPARAM]
user.GetWindowThreadProcessId.argtypes = [w.HWND, c.POINTER(w.DWORD)]
user.GetWindowRect.argtypes = [w.HWND, c.POINTER(w.RECT)]
user.GetWindowTextW.argtypes = [w.HWND, w.LPWSTR, c.c_int]
user.IsWindowVisible.argtypes = user.IsIconic.argtypes = [w.HWND]
user.PostMessageW.argtypes = [w.HWND, w.UINT, w.WPARAM, w.LPARAM]
user.ShowWindowAsync.argtypes = [w.HWND, c.c_int]
kernel.OpenProcess.argtypes = [w.DWORD, w.BOOL, w.DWORD]
kernel.OpenProcess.restype = w.HANDLE
kernel.CloseHandle.argtypes = [w.HANDLE]
kernel.K32EnumProcessModules.argtypes = [w.HANDLE, c.POINTER(w.HMODULE), w.DWORD, c.POINTER(w.DWORD)]
kernel.K32GetModuleFileNameExW.argtypes = [w.HANDLE, w.HMODULE, w.LPWSTR, w.DWORD]


def window(pid):
    result = []

    @enumerate_window
    def visit(hwnd, _):
        owner, rect = w.DWORD(), w.RECT()
        user.GetWindowThreadProcessId(hwnd, c.byref(owner))
        if owner.value == pid and user.IsWindowVisible(hwnd) and user.GetWindowRect(hwnd, c.byref(rect)):
            title = c.create_unicode_buffer(256)
            user.GetWindowTextW(hwnd, title, len(title))
            if ("PCL Living Fork" in title.value and rect.right - rect.left > 350 and rect.bottom - rect.top > 200):
                result.append(hwnd)
        return True

    if not user.EnumWindows(visit, 0):
        raise c.WinError(c.get_last_error())
    return result[0] if result else None


def check_runtime(pid, exe, bundled):
    handle = kernel.OpenProcess(0x0400 | 0x0010, False, pid)  # QueryInformation | VMRead
    if not handle:
        raise c.WinError(c.get_last_error())
    try:
        modules = (w.HMODULE * 2048)()
        needed = w.DWORD()
        if not kernel.K32EnumProcessModules(handle, modules, c.sizeof(modules), c.byref(needed)):
            raise c.WinError(c.get_last_error())
        if needed.value > c.sizeof(modules):
            raise RuntimeError("incomplete module inventory")
        paths = {}
        for mod in modules[:needed.value // c.sizeof(w.HMODULE)]:
            name = c.create_unicode_buffer(32768)
            if kernel.K32GetModuleFileNameExW(handle, mod, name, len(name)):
                path = Path(name.value)
                paths[path.name.lower()] = path
        forbidden = set(paths) & {"presentationcore.dll", "presentationframework.dll", "pcllf.wpf.core.dll",
                                   "wpfgfx_cor3.dll", "wpfgfx_v0400.dll"}
        if forbidden or "coreclr.dll" not in paths:
            raise RuntimeError(f"unexpected desktop runtime, WPF modules {sorted(forbidden)}")
        if paths["coreclr.dll"].parent.samefile(exe.parent) != bundled:
            raise RuntimeError("unexpected source for the loaded .NET runtime")
        print("PASS Windows native modules", len(paths), "bundled CoreCLR" if bundled else "system CoreCLR")
    finally:
        kernel.CloseHandle(handle)


def iconic(hwnd, minimized):
    if minimized:
        user.ShowWindowAsync(hwnd, 6)  # SW_MINIMIZE
    deadline = time.monotonic() + 10
    while time.monotonic() < deadline:
        if bool(user.IsIconic(hwnd)) == minimized and user.IsWindowVisible(hwnd):
            return
        time.sleep(.05)
    raise TimeoutError("window did not minimize" if minimized else "activation did not restore the original window")


def close(hwnd):
    if not user.PostMessageW(hwnd, 0x0010, 0, 0):  # WM_CLOSE
        raise c.WinError(c.get_last_error())


def check_delivery(hwnd, mode):
    title = c.create_unicode_buffer(256)
    user.GetWindowTextW(hwnd, title, len(title))
    if not title.value.startswith("测试世界 · " + mode + " · PCL Living Fork"):
        raise RuntimeError("expected the exported launcher mode in the fixture window title")
    # Cancel the first-run offer. The smoke check must never start an online install.
    for message in (0x100, 0x101):
        if not user.PostMessageW(hwnd, message, 0x1B, 0):
            raise c.WinError(c.get_last_error())
    print("PASS Windows export title and mode", flush=True)
