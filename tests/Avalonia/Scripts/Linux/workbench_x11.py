# SPDX-License-Identifier: MPL-2.0
"""Run with python3 workbench_x11.py /path/to/PCLLF.Linux /path/to/screenshots.

Set PCLLF_FOREGROUND_VT to the active X11 terminal (e.g. tty1) for visible
testing. CI defaults to a private Xvfb display. Requires xdotool, ImageMagick
import and Pillow. The fixture is an empty instance, never launched.
"""
import json
import os
import shutil
from pathlib import Path
import subprocess as sp
import sys
import tempfile
import time

from PIL import Image, ImageChops, ImageStat


def run(app, output, root, catalog=False, foreground_vt=None):
    output.mkdir(parents=True, exist_ok=True)
    config = root / "config/pcllf"
    config.mkdir(parents=True)
    game = root / "game"
    install_cache = os.environ.get("PCLLF_INSTALL_CACHE") if catalog else None
    if install_cache:
        (config / "workspace.json").write_text(json.dumps({"Parallelism": 10}))
        for folder in ("assets", "libraries"):
            shutil.copytree(Path(install_cache) / folder, game / folder, symlinks=True)
    version = game / "versions/1.20.1"
    version.mkdir(parents=True)
    (version / "1.20.1.json").write_text(json.dumps({
        "id": "1.20.1", "type": "release", "mainClass": "net.minecraft.client.main.Main",
        "arguments": {"jvm": [], "game": []}, "javaVersion": {"majorVersion": 17}, "libraries": []
    }))
    (config / "settings.json").write_text(json.dumps({
        "GameRoot": str(game), "JavaPath": "", "Dark": True, "Player": "Steve"
    }))
    living = os.environ.get("PCLLF_LIVING_UI") == "1"
    if living:
        from living_fixture import start_provider
        provider = start_provider(config)
        catalog = False
    os.environ.pop("PCLLF_PREVIEW_HOME", None)
    os.environ.update(XDG_CONFIG_HOME=str(root / "config"), XDG_DATA_HOME=str(root / "data"),
                      XDG_STATE_HOME=str(root / "state"),
                      XDG_CACHE_HOME=str(root / "cache"), AVALONIA_SCREEN_SCALE_FACTORS="1.25" if catalog else "1")
    proc = sp.Popen([app, "--software"], cwd=root)
    expected_size = (1350, 825) if catalog else (1080, 660)

    def main_window(handle):
        kind = sp.check_output(["xprop", "-id", handle, "_NET_WM_WINDOW_TYPE"], text=True)
        if "_NET_WM_WINDOW_TYPE_NORMAL" not in kind:
            return False
        geometry = sp.check_output(["xdotool", "getwindowgeometry", "--shell", handle], text=True)
        dims = dict(line.split("=", 1) for line in geometry.splitlines() if "=" in line)
        return (int(dims["WIDTH"]), int(dims["HEIGHT"])) == expected_size

    def x(*cmd):
        if foreground_vt and cmd[0] != "search":
            if Path("/sys/class/tty/tty0/active").read_text().strip() != foreground_vt:
                raise RuntimeError("Foreground VT changed")
            if cmd[0] != "windowactivate":
                active = sp.check_output(["xdotool", "getactivewindow"], text=True).strip()
                owner = sp.check_output(["xdotool", "getwindowpid", active], text=True)
                if active != window or int(owner) != proc.pid or not main_window(active):
                    raise RuntimeError("Unexpected window, size or focus. Stopping input.")
        return sp.check_output(["xdotool", *map(str, cmd)], text=True).strip()

    try:
        for _ in range(150):
            if proc.poll() is not None:
                raise RuntimeError("Launcher exited during startup")
            try:
                candidates = x("search", "--onlyvisible", "--all", "--pid", proc.pid, "--name", "PCL Living Fork").splitlines()
                window = next(w for w in candidates if not foreground_vt or main_window(w))
                break
            except (sp.CalledProcessError, StopIteration):
                time.sleep(.15)
        else:
            raise RuntimeError("Window did not appear")
        if foreground_vt:
            x("windowactivate", "--sync", window)
        else:
            x("windowfocus", window)
        time.sleep(4)

        def click(xp, yp):
            x("mousemove", "--window", window, xp, yp, "click", 1, "mousemove", "--window", window, 242, 73)
            time.sleep(.95)

        def key(code):
            x("key", code)
            time.sleep(1.1)

        def shot(name, rail=None, size=(1080, 660)):
            path = output / (name + ".png")
            # Grab again after the compositor has settled. An X11 capture can straddle frames.
            previous = None
            for _ in range(6):
                sp.run(["import", "-window", window, "-depth", "8", "-define", "png:compression-level=1", path], check=True, timeout=10)
                image = Image.open(path).convert("RGB")
                if previous and ImageChops.difference(previous, image).getbbox() is None:
                    break
                previous = image
                time.sleep(.20)
            assert image.size == size, (name, image.size)
            if rail is not None:
                values = [image.getpixel((16, 110 + i * 52))[0] for i in range(6)]
                assert values.index(max(values)) == rail and max(values) - min(values) > 12, (name, values)
            print("Captured", name, flush=True)
            return image

        def difference(a, b, rect):
            return sum(ImageStat.Stat(ImageChops.difference(a, b).crop(rect)).mean) / 3

        if os.getenv("PCLLF_INFORMATION_UI") == "1":
            click(32, 370)
            catalog_view = shot("help", 5)
            click(515, 347)
            detail = shot("help-detail", 5)
            assert difference(catalog_view, detail, (355, 115, 995, 500)) > 4
            key("alt+Left")
            restored = shot("help-back", 5)
            assert difference(catalog_view, restored, (360, 170, 990, 430)) < 3
            key("ctrl+f")
            x("type", "--delay", "35", "java")
            time.sleep(.8)
            search = shot("help-search", 5)
            assert difference(catalog_view, search, (400, 190, 930, 525)) > 2
            key("Escape")
            cleared = shot("help-cleared", 5)
            assert difference(catalog_view, cleared, (360, 170, 990, 430)) < 3
            click(160, 350)
            logs = shot("logs", 5)
            click(160, 385)
            links = shot("links", 5)
            click(496, 128)
            filtered = shot("links-filtered", 5)
            assert difference(links, filtered, (355, 535, 990, 606)) > 4
            click(160, 420)
            about = shot("about", 5)
            assert difference(logs, about, (400, 155, 945, 480)) > 4
            click(545, 546)
            expanded = shot("about-expanded", 5)
            assert difference(about, expanded, (360, 570, 980, 608)) > 4
            click(500, 590)
            x("mousemove", "--window", window, 625, 510, "click", "--repeat", "4", 5)
            time.sleep(1.3)
            notices = shot("about-notices", 5)
            assert difference(expanded, notices, (360, 320, 990, 585)) > 4
            key("alt+F4")
            assert proc.wait(timeout=12) == 0
            return

        if os.getenv("PCLLF_APPEARANCE_UI") == "1":
            def first_profile():
                return json.loads((config / "workspace.json").read_text())["Profiles"][0]

            click(32, 617)
            shot("account", 0)
            click(241, 591)
            empty = shot("account-skins", 0)
            # A zero-height SkinView used to pass a text-only page change check.
            assert ImageStat.Stat(empty.crop((191, 180, 287, 350))).stddev[0] > 20
            click(900, 56)
            imported = shot("skin-imported", 0)
            assert difference(empty, imported, (411, 104, 544, 288)) > 6
            x("mousemove", "--window", window, 225, 223, "mousedown", 1,
              "mousemove_relative", "--", 95, 31, "sleep", ".16", "mouseup", 1)
            rotated = shot("skin-rotated", 0)
            assert difference(imported, rotated, (180, 135, 303, 370)) > 12
            key("Home")
            click(268, 469)
            slim = shot("skin-slim", 0)
            assert difference(imported, slim, (185, 453, 296, 486)) > 30
            click(978, 56)
            refreshed = shot("skin-refreshed", 0)
            assert difference(slim, refreshed, (185, 453, 296, 486)) < 3
            click(578, 56)
            cape = shot("cape-empty", 0)
            assert difference(slim, cape, (411, 104, 544, 288)) > 6
            click(519, 56)
            assert difference(slim, shot("skin-return", 0), (411, 104, 544, 283)) < 3
            click(236, 591)
            shot("skin-applied", 0)
            original = Path(first_profile()["Skin"])
            assert original.is_file() and original.parent == root / "data/pcllf/skins"
            x("mousemove", "--window", window, 435, 115)
            time.sleep(.7)
            shot("skin-tools", 0)
            click(431, 112)
            x("type", "--delay", 30, "Wardrobe")
            key("Return")
            shot("skin-renamed", 0)
            assert not original.exists() and Path(first_profile()["Skin"]).stem == "Wardrobe"
            click(239, 595)
            shot("skin-reset", 0)
            assert not first_profile().get("Skin")
            key("Escape")
            click(147, 111)
            microsoft = shot("account-microsoft", 0)
            if os.getenv("PCLLF_LOGIN_DIAGNOSTICS_UI") == "1":
                click(707, 473)
                time.sleep(6)
                results = shot("account-diagnosis", 0)
                assert difference(microsoft, results, (275, 155, 826, 523)) > 10
                click(455, 302)
                expanded = shot("account-diagnosis-detail", 0)
                assert difference(results, expanded, (277, 262, 815, 499)) > 3
                click(455, 302)
                assert difference(results, shot("account-diagnosis-fold", 0), (277, 262, 815, 499)) < 3
                key("Escape")
                assert difference(microsoft, shot("account-diagnosis-closed", 0), (620, 248, 784, 453)) < 3
            click(1056, 24)
            assert proc.wait(timeout=12) == 0
            return

        if living:
            from living_fixture import check_living
            check_living(provider, config, click, x, key, shot, difference, window, output)
            click(1056, 24)
            assert proc.wait(timeout=12) == 0
            return

        if catalog:
            # Read-only catalog unless the separate install fixture is requested.
            def capture(name):
                return shot(name, size=(1350, 825))

            click(40, 203)
            time.sleep(10)
            games = capture("games125")
            click(760, 380)
            x("mousemove", "--window", window, 585, 450)
            time.sleep(.6)
            hovered = capture("release-actions125")
            assert difference(games, hovered, (1060, 430, 1210, 480)) > 6
            key("ctrl+f")
            x("type", "--delay", 100, "1.20.1")
            time.sleep(.8)
            filtered = capture("release-filter125")
            click(643, 295)
            choose = capture("release-config125")
            assert difference(filtered, choose, (495, 172, 1110, 490)) > 8
            if install_cache:
                original = (version / "1.20.1.json").read_bytes()
                click(733, 162)
                key("ctrl+a")
                x("type", "--delay", 60, "Vanilla-acceptance")
                ready = capture("install-ready")
                assert difference(ready, choose, (520, 123, 1100, 277)) > 3
                key("Return")
                capture("install-progress")
                target = game / "versions/Vanilla-acceptance"
                for elapsed in range(600):
                    if (target / "Vanilla-acceptance.json").is_file():
                        break
                    if proc.poll() is not None:
                        raise RuntimeError("Launcher exited while downloading")
                    if elapsed % 30 == 0:
                        assets = sum(1 for item in (game / "assets/objects").glob("*/*") if item.is_file())
                        print(f"Install {elapsed}s: {assets} cached assets", flush=True)
                    time.sleep(1)
                time.sleep(2)
                capture("install-finished")
                metadata = json.loads((target / "Vanilla-acceptance.json").read_text())
                assert metadata["id"] == "1.20.1"
                assert (target / "Vanilla-acceptance.jar").stat().st_size == metadata["downloads"]["client"]["size"]
                assert original == (version / "1.20.1.json").read_bytes()
                assert not list(game.glob(".install-*"))
                assert json.loads((config / "workspace.json").read_text())["Selections"][str(game)] == target.name
                print("Verified install, client size, selection, no replacement and no staging residue", flush=True)
                return
            key("Escape")
            assert difference(filtered, capture("release-back125"), (520, 200, 970, 410)) < 6
            click(210, 234)
            time.sleep(8)
            mods = capture("mods125")
            # Five different covers, not a column of identical placeholder icons.
            patches = [mods.crop((462, 210 + 65*i, 502, 250 + 65*i)) for i in range(5)]
            assert sum(difference(patches[0], other, (2, 2, 38, 38)) > 15 for other in patches[1:]) >= 2
            click(1210, 229)
            liked = capture("liked125")
            assert difference(mods, liked, (1198, 218, 1221, 241)) > 30
            assert len(json.loads((config / "workspace.json").read_text())["Favorites"]) == 1
            click(1190, 150)
            panel = capture("filters125")
            assert difference(liked, panel, (478, 211, 1175, 363)) > 10
            key("Escape")
            click(567, 229)
            time.sleep(2)
            x("mousemove", "--window", window, 701, 724)
            time.sleep(.5)
            detail = capture("detail125")
            assert difference(detail, liked, (459, 178, 1100, 322)) > 8
            # The Mod action strip now includes the dependency graph before Copy name.
            click(936, 278)
            x("type", "--delay", 60, "test-note")
            editing = capture("note-edit125")
            assert difference(detail, editing, (490, 626, 1190, 755)) > 6
            key("Escape")
            cancelled = capture("note-cancel125")
            assert difference(detail, cancelled, (458, 176, 1110, 370)) < 4
            assert "test-note" not in (config / "workspace.json").read_text()
            click(936, 278)
            x("type", "--delay", 60, "local-ote")
            # Move the caret before "ote", tab out, then scroll back to the header.
            # A missed second click must fail both the reveal and the insertion.
            x("key", "Left", "Left", "Left", "Tab")
            x("mousemove", "--window", window, 701, 238, "click", "--repeat", 5, "--delay", 80, 4)
            x("mousemove", "--window", window, 242, 73)
            time.sleep(.95)
            header = capture("note-header125")
            assert difference(detail, header, (458, 176, 1110, 370)) < 4
            click(936, 278)
            reopened = capture("note-reopened125")
            assert difference(header, reopened, (458, 176, 1110, 370)) > 6
            x("type", "--delay", 60, "n")
            click(1075, 700)
            saved = capture("note-saved125")
            assert json.loads((config / "workspace.json").read_text())["Favorites"][0]["Note"] == "local-note"
            assert difference(detail, saved, (458, 176, 1110, 370)) < 4
            click(1152, 673)
            capture("note-removed125")
            assert not json.loads((config / "workspace.json").read_text())["Favorites"][0]["Note"]
            key("Escape")
            restored = capture("results-back125")
            assert difference(restored, liked, (457, 209, 1230, 365)) < 5
            x("mousemove", "--window", window, 700, 540, "click", "--repeat", 10, "--delay", 80, 5)
            time.sleep(1.1)
            pager = capture("pager125")
            assert difference(pager, liked, (454, 132, 1230, 169)) < 3
            assert difference(pager, liked, (461, 210, 1150, 496)) > 9
            click(615, 342)
            time.sleep(.5)
            key("Escape")
            back = capture("scroll-back125")
            assert difference(pager, back, (466, 212, 1180, 601)) < 5
            click(40, 268)
            capture("favorites125")
            click(40, 332)
            capture("halo125")
            click(40, 397)
            click(195, 224)
            capture("java125")
            click(40, 464)
            click(216, 311)
            tools = capture("tools125")
            click(690, 416)
            x("type", "--delay", 25, "https://example.invalid/sample.zip")
            time.sleep(.6)
            form = capture("tools-input125")
            assert difference(tools, form, (576, 523, 689, 557)) > 8
            click(1320, 31)
            assert proc.wait(timeout=12) == 0
            return

        home = shot("home", 0)
        click(350, 71)
        opened = shot("options", 0)
        assert difference(home, opened, (115, 110, 365, 230)) > 12
        click(32, 318)
        launch = shot("settings", 4)
        click(950, 499)
        toggle = shot("log-on", 4)
        assert difference(launch, toggle, (930, 487, 973, 512)) > 45
        assert json.loads((config / "workspace.json").read_text())["ShowLog"]
        click(950, 499)
        for name, y in [("java", 180), ("sync", 215), ("downloads", 280), ("backup", 315),
                        ("appearance", 380), ("general", 415), ("language", 450),
                        ("experiments", 485), ("updates", 520)]:
            click(164, y)
            shot(name, 4)
        key("Escape")
        restored = shot("home-restored", 0)
        assert difference(opened, restored, (115, 110, 365, 230)) < 5
        click(350, 71)
        click(133, 598)
        listing = shot("instances", 0)
        click(445, 121)
        x("type", "zz-test-zz")
        time.sleep(.55)
        none = shot("no-match", 0)
        key("Escape")
        cleared = shot("cleared", 0)
        rect = (361, 160, 957, 295)
        assert difference(listing, none, rect) > 5
        assert difference(listing, cleared, rect) < 5
        click(906, 232)
        shot("starred", 0)
        saved = json.loads((config / "workspace.json").read_text())
        assert saved["Games"][str(version)]["Pinned"]
        click(906, 232)
        click(946, 120)
        tiles = shot("tiles", 0)
        assert difference(tiles, listing, (376, 213, 977, 290)) > 6
        click(984, 120)
        x("mousemove", "--window", window, 545, 230, "click", 3)
        time.sleep(.95)
        right = shot("instance-right", 0)
        assert difference(right, listing, (371, 160, 893, 380)) > 8
        key("Escape")
        click(425, 238)
        picked = shot("picked", 0)
        assert difference(home, picked, (115, 120, 365, 500)) < 6
        click(350, 598)
        shot("instance-settings", 0)
        x("mousemove", "--window", window, 660, 280, "click", 8, "mousemove", "--window", window, 242, 73)
        time.sleep(1)
        assert difference(home, shot("back", 0), (115, 120, 365, 500)) < 6
        click(32, 617)
        account = shot("account", 0)
        click(971, 356)
        add_card = shot("account-add", 0)
        assert difference(account, add_card, (610, 248, 795, 445)) > 9
        click(697, 426)
        x("type", "--delay", 15, "XfceCheck")
        key("Return")
        active = shot("account-two", 0)
        def read_account():
            return json.loads((config / "workspace.json").read_text())
        assert read_account()["ProfileName"] == "XfceCheck"
        click(557, 352)  # Bring the rear account forward without making it active.
        first = shot("account-rear", 0)
        assert difference(active, first, (618, 353, 790, 459)) > 5
        assert read_account()["ProfileName"] == "XfceCheck"
        click(701, 441)
        assert read_account()["ProfileName"] == "Steve"
        before_edit = shot("account-used", 0)
        click(762, 528)
        editor = shot("account-uuid", 0)
        assert difference(before_edit, editor, (621, 234, 783, 456)) > 10
        key("Escape")
        assert difference(before_edit, shot("account-uuid-closed", 0), (621, 234, 783, 456)) < 3
        x("mousemove", "--window", window, 729, 323, "mousedown", 1,
          "mousemove_relative", "--", -135, 0, "sleep", ".14", "mouseup", 1)
        time.sleep(1)
        drag = shot("account-drag", 0)
        assert difference(drag, before_edit, (644, 357, 771, 390)) > 3
        click(768, 193)
        armed = shot("account-delete-confirm", 0)
        assert difference(drag, armed, (699, 178, 784, 209)) > 5
        key("Escape")
        assert difference(drag, shot("account-delete-cancel", 0), (699, 178, 784, 209)) < 3
        assert len(read_account()["Profiles"]) == 2
        x("mousemove", "--window", window, 685, 330, "click", 4)
        time.sleep(1)
        assert difference(account, shot("account-wheel", 0), (620, 248, 784, 450)) < 3
        click(971, 356)
        click(768, 193)
        click(740, 193)
        shot("account-removed", 0)
        assert [p["Name"] for p in read_account()["Profiles"]] == ["Steve"]
        click(241, 591)
        library = shot("account-skins", 0)
        assert difference(library, account, (625, 221, 785, 464)) > 12
        key("Escape")
        click(147, 111)
        shot("account-microsoft", 0)
        click(292, 110)
        shot("account-site", 0)
        click(213, 110)
        key("Escape")
        click(744, 94)
        shot("living", 0)
        click(661, 94)
        click(32, 370)
        shot("help", 5)
        for name, y in [("agent", 145), ("schematics", 180), ("worlds", 215), ("tools", 250),
                        ("logs", 350), ("links", 385), ("about", 420)]:
            click(160, y)
            shot(name, 5)
        click(32, 318)
        again = shot("settings-again", 4)
        assert difference(launch, again, (360, 150, 985, 605)) < 5
        x("mousemove", "--window", window, 660, 280, "click", 9, "mousemove", "--window", window, 242, 73)
        time.sleep(1)
        shot("second-back", 0)
        click(32, 267)
        shot("multiplayer", 3)
        click(32, 213)
        shot("favorites", 2)
        click(32, 110)
        click(976, 24)
        shot("day")
        x("windowsize", window, 760, 540)
        expected_size = (760, 540)
        time.sleep(.8)
        click(32, 318)
        shot("compact", size=(760, 540))
        click(32, 110)
        click(736, 24)
        assert proc.wait(timeout=12) == 0
    finally:
        if living:
            provider.shutdown()
            provider.server_close()
        if proc.poll() is None:
            proc.terminate()
            proc.wait(timeout=10)


if __name__ == "__main__":
    app_path, destination = map(lambda p: Path(p).resolve(), sys.argv[1:])
    with tempfile.TemporaryDirectory(prefix="pcllf-ui-") as directory:
        tty = os.getenv("PCLLF_FOREGROUND_VT")
        if tty:
            if not os.getenv("DISPLAY") or Path("/sys/class/tty/tty0/active").read_text().strip() != tty:
                raise RuntimeError("The specified foreground X11 desktop is not active")
            run(app_path, destination, Path(directory), os.getenv("PCLLF_RESOURCE_UI") == "1", tty)
            sys.exit(0)
        with sp.Popen(["Xvfb", "-displayfd", "1", "-screen", "0", "1560x960x24", "-nolisten", "tcp"],
                      stdout=sp.PIPE, text=True) as server:
            try:
                display = server.stdout.readline().strip()
                if not display.isdecimal():
                    raise RuntimeError("Xvfb failed")
                os.environ["DISPLAY"] = ":" + display
                os.environ.pop("WAYLAND_DISPLAY", None)
                run(app_path, destination, Path(directory), os.getenv("PCLLF_RESOURCE_UI") == "1")
            finally:
                server.terminate()
