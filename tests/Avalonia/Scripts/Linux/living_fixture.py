# SPDX-License-Identifier: MPL-2.0
"""Loopback-only SSE fixture for the Living UI. Never reads the user's model profile."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from threading import Thread, Event
import json
import subprocess as sp
import time

from PIL import Image


def start_provider(config):
    sample = config.parents[1] / "data/pcllf/skills/local-example"
    sample.mkdir(parents=True)
    (sample / "SKILL.md").write_text("---\nname: local-example\ndescription: Verify local discovery\n---\n\nLocal guide.\n")

    class SimulatedChat(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_POST(self):
            if self.path != "/v1/chat/completions":
                self.send_error(404)
                return
            body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            self.server.calls.append(body)
            number = len(self.server.calls)
            if number == 4:
                self.server.fail.wait(18)
                self.send_error(400, "Simulated failure while a second message is queued")
                return
            self.send_response(200)
            self.send_header("Content-Type", "text/event-stream")
            self.end_headers()

            def chunk(delta, finish=None):
                item = {"id": "chatcmpl-fixture", "object": "chat.completion.chunk",
                        "model": "local-test", "created": 1700000000,
                        "choices": [{"index": 0, "delta": delta, "finish_reason": finish}]}
                self.wfile.write(("data: " + json.dumps(item) + "\n\n").encode())
                self.wfile.flush()
            try:
                chunk({"role": "assistant", "content": "本地模拟回复"})
                if number == 1:
                    self.server.resume.wait(18)
                if number == 3:
                    self.server.stop.wait(12)
                chunk({"content": f" {number}，已收到你的问题。"})
                if number == 2:
                    chunk({"content": "\n\n### 检查结果\n\n- **实例** \x601.20.1\x60\n\n"
                                     "\x60\x60\x60text\nlocal fixture\n\x60\x60\x60\n\n| 检查项 | 状态 |\n| --- | --- |\n| Java | 17 |"})
                chunk({}, "stop")
                self.wfile.write(b"data: [DONE]\n\n")
            except (BrokenPipeError, ConnectionResetError):
                pass

    server = ThreadingHTTPServer(("127.0.0.1", 0), SimulatedChat)
    server.calls = []
    server.resume, server.stop, server.fail = Event(), Event(), Event()
    Thread(target=server.serve_forever, daemon=True).start()
    (config / "workspace.json").write_text(json.dumps({
        "Model": "local-test", "Endpoint": f"http://127.0.0.1:{server.server_port}/v1",
        "AgentInstructions": "UI fixture", "Motion": True
    }))
    return server


def check_living(server, config, click, x, key, shot, diff, window, output):
    def wait_for(count):
        for _ in range(60):
            if len(server.calls) == count:
                return
            time.sleep(.15)
        raise AssertionError(f"Expected {count} local requests, got {len(server.calls)}")

    click(744, 93)
    hello = shot("living-welcome", 0)
    click(702, 278)
    mood = shot("living-reaction", 0)
    assert diff(hello, mood, (633, 234, 776, 320)) > 2
    click(605, 453)
    filled = shot("living-suggestion", 0)
    assert diff(hello, filled, (438, 340, 780, 362)) > 7
    click(418, 395)
    quick = shot("living-quick", 0)
    assert diff(filled, quick, (445, 155, 669, 320)) > 12
    click(492, 214)
    local = shot("living-local-menu", 0)
    click(511, 193)
    report = shot("living-local-report", 0)
    assert diff(local, report, (512, 386, 865, 512)) > 8
    key("Escape")
    click(418, 395)
    click(496, 249)
    guides = shot("living-skills", 0)
    click(512, 193)
    preview = shot("living-guide", 0)
    assert diff(guides, preview, (506, 370, 851, 504)) > 8
    key("Escape")
    click(515, 395)
    shot("living-permission", 0)
    key("Escape")
    click(914, 395)
    shot("living-effort", 0)
    key("Escape")
    click(976, 95)
    shot("living-drawer", 0)
    key("Escape")
    assert not server.calls
    click(964, 393)
    wait_for(1)
    thinking = shot("living-thinking", 0)
    assert diff(hello, thinking, (467, 326, 895, 455)) > 8
    assert server.calls[0]["messages"][0]["role"] == "system"
    assert "报错" in server.calls[0]["messages"][-1]["content"]
    click(574, 545)
    x("type", "--delay", 20, "question-two")
    key("Return")
    shot("living-queued", 0)
    assert len(server.calls) == 1
    server.resume.set()
    wait_for(2)
    time.sleep(1.4)
    assert server.calls[1]["messages"][-1]["content"] == "question-two"
    assert any(m["role"] == "assistant" for m in server.calls[1]["messages"])
    shot("living-answered", 0)
    click(551, 545)
    x("type", "--delay", 20, "cancel-me")
    key("Return")
    wait_for(3)
    click(966, 586)
    shot("living-stopped", 0)
    server.stop.set()
    click(551, 545)
    x("type", "--delay", 20, "test-error")
    key("Return")
    wait_for(4)
    click(552, 545)
    x("type", "--delay", 20, "retain-this-draft")
    key("Return")
    server.fail.set()
    time.sleep(1.4)
    paused = shot("living-unsent", 0)
    assert len(server.calls) == 4
    click(941, 480)
    restored = shot("living-restored", 0)
    assert diff(paused, restored, (648, 466, 975, 498)) > 6
    assert len(server.calls) == 4
    key("Return")
    wait_for(5)
    assert server.calls[4]["messages"][-1]["content"] == "retain-this-draft"
    click(946, 95)
    fresh = shot("living-fresh", 0)
    assert diff(hello, fresh, (485, 200, 934, 442)) < 2
    click(975, 93)
    shot("living-history", 0)
    key("Escape")
    click(32, 370)
    click(163, 142)
    settings = shot("living-settings", 5)
    click(468, 331)
    presets = shot("living-presets", 5)
    assert diff(settings, presets, (401, 373, 960, 520)) > 8
    click(551, 217)
    tools = shot("living-tools", 5)
    click(624, 217)
    extensions = shot("living-extensions", 5)
    assert diff(tools, extensions, (368, 305, 973, 503)) > 6
    click(472, 217)
    shot("living-options", 5)
    click(952, 483)
    click(949, 592)
    assert not json.loads((config / "workspace.json").read_text())["AgentPersona"]
    click(32, 110)
    no_art = shot("living-no-art", 0)
    assert diff(hello, no_art, (632, 233, 776, 320)) > 12

    # Sample moving frames independently of the settle-and-compare screenshot helper.
    x("mousemove", "--window", window, 32, 267, "click", 1)
    frames = []
    for i in range(9):
        path = output / f"halo-entry-{i}.png"
        sp.run(["import", "-window", window, "-define", "png:compression-level=1",
                "-depth", "8", path], check=True, timeout=10)
        frames.append(Image.open(path).convert("RGB"))
        time.sleep(.062)
    time.sleep(1.6)
    still = shot("halo-idle", 3)
    settled = [im for im in frames if diff(im, still, (429, 168, 542, 226)) < 1.5]
    assert sum(diff(im, still, (619, 143, 741, 268)) > 1 for im in settled) >= 2
    print("Verified Living controls, local streaming, queue, cancellation and halo motion", flush=True)
