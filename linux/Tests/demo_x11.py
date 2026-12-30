# SPDX-License-Identifier: MPL-2.0
"""Optional foreground check using an already complete vanilla 1.20.1 installation.

Usage: PCLLF_FOREGROUND_VT=tty1 python3 demo_x11.py launcher game java output
Copies only vanilla assets, libraries, version JSON and JAR into a temporary
profile. This starts a real game. No interaction with the world selection UI.
"""
import json
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time


def foreground():
    tty = os.environ["PCLLF_FOREGROUND_VT"]
    if not os.getenv("DISPLAY") or Path("/sys/class/tty/tty0/active").read_text().strip() != tty:
        raise RuntimeError("Expected X11 foreground desktop is not active")


def x(*args):
    foreground()
    return sp.check_output(["xdotool", *map(str, args)], text=True, timeout=6).strip()


def active(pid):
    handle = x("getactivewindow")
    if int(x("getwindowpid", handle)) != pid:
        raise RuntimeError("Windows changed. Stopping input.")
    return handle


def capture(pid, filename):
    sp.run(["import", "-window", active(pid), "-depth", "8", filename], check=True, timeout=12)
    print("Captured", filename.name, flush=True)


def wait_for(action, timeout, description):
    until = time.monotonic() + timeout
    while time.monotonic() < until:
        foreground()
        result = action()
        if result:
            return result
        time.sleep(.5)
    raise TimeoutError(description)


def run(app, source, java, output, profile):
    foreground()
    output.mkdir(parents=True, exist_ok=True)
    game = profile / "game"
    version = Path("versions/1.20.1")
    (game / version).mkdir(parents=True)
    for name in ("1.20.1.jar", "1.20.1.json"):
        shutil.copyfile(source / version / name, game / version / name)
    for directory in ("assets", "libraries"):
        shutil.copytree(source / directory, game / directory)
    # Only this disposable game directory skips first-run accessibility onboarding.
    # Otherwise the first rendered screen would not be the demo main menu.
    (game / "options.txt").write_text("version:3465\nonboardAccessibility:false\n")
    config = profile / "config"
    config.mkdir()
    (config / "settings.json").write_text(json.dumps({
        "GameRoot": str(game), "JavaPath": str(java), "Dark": True, "Player": "Steve"
    }))
    (config / "workspace.json").write_text(json.dumps({"Memory": 1536, "Visibility": 4}))
    log = profile / "logs/latest.log"
    env = dict(os.environ, JAVA_HOME=str(java.parent.parent), PCLLF_PREVIEW_HOME=str(profile), LC_ALL="C.UTF-8",
               AVALONIA_SCREEN_SCALE_FACTORS="1")
    proc = sp.Popen([app, "--software"], env=env, cwd=profile)
    child = None
    try:
        def opened():
            if proc.poll() is not None:
                raise RuntimeError("Launcher exited early")
            try:
                return active(proc.pid)
            except (sp.CalledProcessError, RuntimeError):
                return None

        handle = wait_for(opened, 25, "Launcher did not take focus")
        time.sleep(5)
        capture(proc.pid, output / "demo-before.png")
        if x("getwindowname", handle) != "PCL Living Fork · Linux":
            raise RuntimeError("Unexpected launcher window")
        active(proc.pid)
        x("key", "Return")

        def trial_dialog():
            dialog = active(proc.pid)
            return dialog if dialog != handle and x("getwindowname", dialog) == "正版验证" else None

        dialog = wait_for(trial_dialog, 15, "Missing explicit demo choice")
        time.sleep(.5)
        if active(proc.pid) != dialog:
            raise RuntimeError("Trial window lost focus")
        capture(proc.pid, output / "demo-choice.png")
        x("key", "space")

        def game_process():
            # The .NET launcher may fork from a worker thread.
            for task in Path(f"/proc/{proc.pid}/task").glob("*/children"):
                try:
                    for pid in task.read_text().split():
                        if matches(pid):
                            return int(pid)
                except FileNotFoundError:
                    pass

        def matches(pid):
            p = Path("/proc") / str(pid)
            return (p / "exe").resolve() == java and (p / "cwd").resolve() == game

        child = wait_for(game_process, 35, "No Java child in the temporary game directory")
        args = Path(f"/proc/{child}/cmdline").read_bytes().split(b"\0")
        for flag in (b"--demo", b"--disableMultiplayer", b"net.minecraft.client.main.Main"):
            if flag not in args:
                raise RuntimeError("Unexpected launch mode")
        print("Verified game child PID, working directory, vanilla main, --demo and --disableMultiplayer", flush=True)

        def ready():
            if not matches(child):
                raise RuntimeError("Game exited before atlas creation")
            return log.exists() and "blocks.png-atlas" in log.read_text(errors="replace")

        wait_for(ready, 150, "Game initialization timed out")
        time.sleep(10)
        capture(child, output / "demo-menu.png")
        active(child)
        x("key", "alt+F4")
        wait_for(lambda: not matches(child), 30, "Minecraft did not exit normally")
        wait_for(opened, 15, "Launcher did not regain focus")
        time.sleep(2)
        capture(proc.pid, output / "demo-after.png")
        if "Stopping!" not in log.read_text(errors="replace"):
            raise RuntimeError("Missing game shutdown marker")
        record = json.loads((profile / "logs/LastGameRun.json").read_text(encoding="utf-8-sig"))
        if (record["ProcessId"] != child or record["GameVersion"] != "1.20.1" or
                record["Outcome"] != "Normal" or record["ExitCode"] != 0 or not record["EndedAt"]):
            raise RuntimeError("Game journal did not capture the demo's normal shutdown")
        for point in ((32, 370), (160, 350)):
            x("mousemove", "--window", active(proc.pid), *point, "click", 1)
            time.sleep(1.5)
        capture(proc.pid, output / "demo-logs.png")
        print("Verified demo PID, 1.20.1, normal exit and logs page", flush=True)
        active(proc.pid)
        x("key", "alt+F4")
        if proc.wait(timeout=15) != 0:
            raise RuntimeError("Launcher failed to close")
        print("Demo exited and launcher closed", flush=True)
    finally:
        if proc.poll() is None:
            if child and matches(child):
                os.kill(child, 15)
                wait_for(lambda: not matches(child), 20, "Test Java is still using the temporary profile")
            proc.terminate()
            proc.wait(timeout=10)


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="pcllf-demo-") as tmp:
        run(*(Path(p).resolve(strict=i < 3) for i, p in enumerate(sys.argv[1:])), Path(tmp))
