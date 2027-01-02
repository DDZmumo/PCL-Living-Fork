#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Check a failed trial on the same macOS desktop, without publishing JVM arguments or dumps."""
import ctypes as c
import hashlib
from pathlib import Path
import subprocess
import sys
import tempfile
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from check_package import mac_executable, mac_window


def probe(archive):
    # Same GLFW as the pinned 1.20.1 client, called on the main thread without Java.
    with zipfile.ZipFile(archive) as jar:
        data = jar.read("macos/arm64/org/lwjgl/glfw/libglfw.dylib")
    if hashlib.sha256(data).hexdigest() != "0ce5b53787f9a4eff35f52cebb851b391a89db8decebf7b9030ccb297edbf33c":
        raise ValueError("unexpected GLFW library")
    with tempfile.TemporaryDirectory() as folder:
        path = Path(folder) / "libglfw.dylib"
        path.write_bytes(data)
        glfw = c.CDLL(str(path))
        glfw.glfwCreateWindow.argtypes = [c.c_int, c.c_int, c.c_char_p, c.c_void_p, c.c_void_p]
        glfw.glfwCreateWindow.restype = c.c_void_p
        glfw.glfwDestroyWindow.argtypes = [c.c_void_p]
        if not glfw.glfwInit():
            raise RuntimeError("GLFW initialization failed")
        try:
            glfw.glfwWindowHint(0x20004, 0)  # GLFW_VISIBLE
            glfw.glfwWindowHint(0x22002, 3)  # GLFW_CONTEXT_VERSION_MAJOR
            glfw.glfwWindowHint(0x22003, 2)  # GLFW_CONTEXT_VERSION_MINOR
            glfw.glfwWindowHint(0x22006, 1)  # GLFW_OPENGL_FORWARD_COMPAT
            glfw.glfwWindowHint(0x22008, 0x32001)  # GLFW_OPENGL_CORE_PROFILE
            window = glfw.glfwCreateWindow(320, 240, b"GLFW probe", None, None)
            if window:
                glfw.glfwDestroyWindow(window)
                return 0
            code = glfw.glfwGetError(None)
            if not code:
                raise RuntimeError("GLFW did not return a diagnostic")
            return code
        finally:
            glfw.glfwTerminate()


def diagnose(java, pid, archive):
    if mac_executable(pid) != java.resolve():
        raise RuntimeError("trial JVM no longer active")
    print("JVM visible window", bool(mac_window(pid)), flush=True)
    tool = java.with_name("jcmd")
    def query(command):
        response = subprocess.run([tool, str(pid), command], timeout=10, capture_output=True, check=True)
        return response.stdout.decode("utf-8", "replace")
    args = query("VM.command_line")
    # -XstartOnFirstThread is an option of the macOS Java launcher. It may
    # already have been consumed by the time HotSpot exposes VM.command_line.
    command = subprocess.run(["/bin/ps", "-ww", "-p", str(pid), "-o", "command="],
                             capture_output=True, timeout=5, check=True).stdout.decode("utf-8", "replace")
    first = "-XstartOnFirstThread" in command.split()
    demo = "--demo" in args.split() or "--demo" in command.split()
    print("Process first thread", first, "trial", demo, flush=True)
    trace = query("Thread.print")
    markers = ["TinyFileDialogs", "org.lwjgl.glfw.GLFW", "com.mojang.blaze3d", "org.lwjgl.opengl",
               "org.lwjgl.system", "net.minecraft.client.main", "java.awt", "sun.lwawt.macosx",
               "GLFWErrorCallback", "java.net.Socket", "java.lang.ProcessImpl.waitFor",
               "GLFW.glfwCreateWindow", "GLFW.glfwInit", "TinyFileDialogs.ntinyfd_messageBox"]
    print("Thread markers", [x for x in markers if x in trace], flush=True)
    error = probe(archive)
    print("Independent GLFW OpenGL 3.2 creation result", error, flush=True)
    # GLFW_API_UNAVAILABLE / GLFW_VERSION_UNAVAILABLE / GLFW_FORMAT_UNAVAILABLE.
    # Only classify an unsupported worker if both Java and the independent probe agree.
    if first and demo and error in (65542, 65543, 65545) and ("org.lwjgl.glfw.GLFW" in trace or "TinyFileDialogs" in trace):
        return 42
    return 0


if __name__ == "__main__":
    sys.exit(diagnose(Path(sys.argv[1]), int(sys.argv[2]), Path(sys.argv[3])))
