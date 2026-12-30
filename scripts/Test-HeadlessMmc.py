#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Exercise managed MMC binding and, on Windows, the genuine Java/session boundary."""
import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import zipfile


ENTRY = r'''package fixture;
import java.nio.file.*;
import java.util.*;
public final class Smoke {
    public static final class Tweak {}
    public static void main(String[] args) throws Exception {
        List<String> argv = Arrays.asList(args);
        if (!Files.isSameFile(Paths.get(""), Paths.get(args[0]))) throw new Exception("wrong directory");
        if (!"yes".equals(System.getProperty("managed.fixture"))) throw new Exception("package preferences");
        if (!"local".equals(System.getProperty("managed.patch"))) throw new Exception("component arguments");
        if (!"fixture_secret".equals(System.getenv("PCLLF_FIXTURE"))) throw new Exception("package environment");
        if (!System.getProperty("pcllf.mmc.session", "").matches("[a-f0-9]{32}")) throw new Exception("missing nonce");
        if (System.getenv("JAVA_TOOL_OPTIONS") != null) throw new Exception("unexpected injection");
        if (!argv.contains("fixture.Smoke$Tweak")) throw new Exception("missing tweaker");
        if (args[2].isEmpty() || !args[2].equals(args[3])) throw new Exception("offline identity");
        Files.write(Paths.get("observed.txt"), argv.subList(4, argv.size()));
        System.err.println("fixture_secret");
        System.out.print("Created");
        for (int i = 0; i < 1024; i++) System.out.print("xxxxxxxx");
        System.out.println(" textures test-atlas");
        if (args[1].equals("Wait")) Thread.sleep(90000);
        if (args[1].equals("Crash")) System.exit(23);
    }
}
'''


def jar(entries):
    out = io.BytesIO()
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as archive:
        for name, content in entries.items():
            archive.writestr(name, content)
    return out.getvalue()


def write_pack(path, classes, major, commands=False, main_class="fixture.Smoke"):
    # A self-contained 1.7.10 pack with complete local Minecraft and Forge overrides.
    # This exercises GTNH's launch-chain shape without redistributing a commercial game.
    def local(name):
        return {"name": f"fixture:{name}:1", "MMC-hint": "local", "MMC-filename": f"{name}.jar"}

    manifest = {"formatVersion": 1, "components": [
        {"uid": "net.minecraft", "version": "1.7.10"},
        {"uid": "net.minecraftforge", "version": "10.13.4.1614"}]}
    index = b'{"objects":{}}'
    minecraft = dict(manifest["components"][0], formatVersion=1, mainClass="fixture.Smoke",
                     mainJar=local("client"), libraries=[local("bootstrap")],
                     compatibleJavaMajors=[major],
                     minecraftArguments="${game_directory} ${auth_player_name} ${auth_access_token} ${client_token}",
                     assetIndex={"id": "fixture", "url": "https://fixture.invalid/assets.json",
                                 "sha1": hashlib.sha1(index).hexdigest(), "size": len(index)})
    forge = dict(manifest["components"][1], formatVersion=1, mainClass=main_class)
    forge.update({"+libraries": [local("forge")], "+tweakers": ["fixture.Smoke$Tweak"],
                  "+jvmArgs": ["-Dmanaged.patch=local"]})
    cfg = ("name=Fixture\nOverrideJavaArgs=true\nJvmArgs=-Dmanaged.fixture=yes\n"
           "OverrideEnv=true\nEnv=PCLLF_FIXTURE=fixture_secret\n"
           "OverrideMemory=true\nMinMemAlloc=128\nMaxMemAlloc=384\n")
    if commands:
        cfg += "OverrideCommands=true\nPreLaunchCommand=never_execute_fixture_secret\n"
    with zipfile.ZipFile(path, "w") as archive:
        archive.writestr("pack/mmc-pack.json", json.dumps(manifest))
        archive.writestr("pack/instance.cfg", cfg)
        archive.writestr("pack/patches/net.minecraft.json", json.dumps(minecraft))
        archive.writestr("pack/patches/net.minecraftforge.json", json.dumps(forge))
        archive.writestr("pack/libraries/client.jar", jar(classes))
        archive.writestr("pack/libraries/bootstrap.jar", jar({"marker": "minecraft"}))
        archive.writestr("pack/libraries/forge.jar", jar({"marker": "forge"}))
        archive.writestr("pack/.minecraft/config/owned.txt", "keep")


def test(dll, migration, home):
    java = home / "bin" / ("java.exe" if os.name == "nt" else "java")
    javac = home / "bin" / ("javac.exe" if os.name == "nt" else "javac")
    assert java.is_file() and javac.is_file(), "A JDK is required to compile the owned fixture"
    with tempfile.TemporaryDirectory(prefix="mm") as temp:
        base = Path(temp).resolve()
        workspace = base / "w"
        local = base / "isolated"
        local.mkdir()
        env = dict(os.environ)
        for key in ("HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "DOTNET_CLI_HOME",
                    "XDG_CONFIG_HOME", "XDG_CACHE_HOME", "XDG_DATA_HOME", "TMPDIR", "TEMP", "TMP"):
            env[key] = str(local)
        for key in ("JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS", "JDK_JAVA_OPTIONS", "CLASSPATH"):
            env.pop(key, None)

        def invoke(binary, *args, code=0):
            result = subprocess.run(["dotnet", str(binary), *args], cwd=base, env=env, capture_output=True,
                                    timeout=60, encoding="utf-8")
            assert "fixture_secret" not in result.stdout + result.stderr, "sensitive output escaped the host"
            assert result.returncode == code, (result.returncode, result.stdout, result.stderr)
            assert not (result.stdout if code else result.stderr), "unexpected secondary stream"
            return result.stderr if code else result.stdout

        def run(command, *args, code=0):
            return json.loads(invoke(dll, command, "--workspace", str(workspace), *args, code=code))

        assert "mmc-inspect" in invoke(dll, "mmc-inspect", "--help")
        run("init")
        runtime = json.loads(invoke(dll, "java", "--executable", str(java)))["runtimes"][0]
        major = int(runtime["version"].split(".")[0])
        architecture = {"x64": "x86_64", "arm64": "arm64", "x86": "x86",
                        "x86_64": "x86_64", "aarch64": "arm64"}[runtime["architecture"].lower()]
        source = base / "Smoke.java"
        source.write_text(ENTRY, encoding="utf-8")
        subprocess.run([str(javac), "-encoding", "UTF-8", "-d", str(base), str(source)],
                       cwd=base, env=env, timeout=30, check=True)
        classes = {"fixture/" + f.name: f.read_bytes() for f in (base / "fixture").glob("*.class")}
        assert len(classes) == 2

        def publish(name, **kwargs):
            pack = workspace / "pack.zip"
            write_pack(pack, classes, major, **kwargs)
            identity = invoke(migration, "--import-headless-mmc-fixture", str(workspace), name,
                              architecture, str(major)).strip()
            pack.unlink()
            return identity

        name = "离线 한 MMC"
        identity = publish(name)
        args = ["--instance", name]
        root = workspace / "versions" / name
        game = root / ".minecraft"
        assert (game / "config" / "owned.txt").read_text() == "keep"

        def files():
            return {p.relative_to(root): hashlib.sha256(p.read_bytes()).digest() for p in root.rglob("*") if p.is_file()}

        snapshot = files()
        plan = run("mmc-inspect", *args)
        assert plan["managedId"] == identity and plan["generation"] == 1
        assert plan["gameRootLeaf"] == ".minecraft" and plan["minecraftVersion"] == "1.7.10"
        assert plan["mainClass"] == "fixture.Smoke" and plan["libraries"] == 3
        assert plan["javaMajor"] == major and plan["architecture"] == architecture
        assert plan["requiredClasses"] == 2 and len(plan["boundFingerprint"]) == 64
        assert not plan["requiresCommandConfirmation"] and plan["hostSupportsExecution"] == (os.name == "nt")
        assert files() == snapshot and not (game / "observed.txt").exists()
        assert run("mmc-inspect", *args, "--offline", "Player", code=2)["error"] == "invalid_arguments"
        assert run("launch", *args, code=3)["error"] == "authorization_required"
        launch = [*args, "--java", str(java)]
        if os.name == "nt":
            env["JAVA_TOOL_OPTIONS"] = "-javaagent:missing_inherited_option.jar"
            preview = run("plan", *launch, "--offline", "Player")
            assert not preview["started"] and preview["managed"] == plan and preview["memoryMiB"] == 384
            assert not (game / "observed.txt").exists()
            assert not (root / "PCL" / "MmcSessions").exists()
            world = game / "saves" / "旧版 World"
            world.mkdir(parents=True)
            (world / "level.dat").write_bytes(b"owned fixture")
            for command in ("plan", "launch"):
                refused = run(command, *launch, "--offline", "Player", "--world", world.name, code=1)
                assert refused["error"] == command + "_failed" and not (game / "observed.txt").exists()
            assert not (root / "PCL" / "MmcSessions").exists()
            result = run("launch", *launch, "--offline", "Player", "--server", "localhost:25566")
            assert result["exitCode"] == 0 and result["ready"] and result["processId"] > 0
            assert (game / "observed.txt").read_text(encoding="utf-8").splitlines()[-4:] == ["--width", "854", "--height", "480"]
            assert "--server\nlocalhost\n--port\n25566\n" in (game / "observed.txt").read_text(encoding="utf-8")
            failed = run("launch", *launch, "--offline", "Crash", code=1)
            assert failed == {"error": "game_exit", "exitCode": 23}
            assert "canceled" in invoke(migration, "--cancel-headless-mmc-fixture", str(workspace), name, str(java))
            assert not list((root / "PCL" / "MmcSessions").iterdir())
            history = root / "PCL" / "MmcSessionHistory"
            for record in ("Launching.record", "Running.record", "Exited.record"):
                assert len(list(history.glob("*/" + record))) == 3
            assert not list((workspace / "runtime" / ".pcllf-mmc-pins" / "pins").rglob("*.json"))
            env.pop("JAVA_TOOL_OPTIONS")
            print("PASS Windows managed plan, Java, server, session receipts, cancellation, exit and pin release")
        else:
            for command in ("plan", "launch"):
                assert run(command, *launch, "--offline", "Player", code=5)["error"] == "unsupported_platform"
            assert files() == snapshot and not (workspace / "runtime").exists()
            print("PASS explicit Windows platform refusal. Windows process execution was not tested.")

        publish("Commands", commands=True)
        assert run("mmc-inspect", "--instance", "Commands")["requiresCommandConfirmation"]
        refusal = run("launch", "--instance", "Commands", "--offline", "Player", "--decision", "continue", code=4)
        assert refusal["error"] == "mmc_command_confirmation_required"
        publish("Missing", main_class="fixture.Absent")
        assert run("mmc-inspect", "--instance", "Missing", code=1)["error"] == "mmc-inspect_failed"
        jar_path = root / "libraries" / "client.jar"
        original = jar_path.read_bytes()
        jar_path.write_bytes(original + b"damage")
        run("mmc-inspect", *args, code=1)
        assert jar_path.read_bytes() == original + b"damage"
        jar_path.write_bytes(original)
        assert run("mmc-inspect", *args) == plan
        projection = root / (name + ".json")
        projection.write_bytes(projection.read_bytes() + b" ")
        run("mmc-inspect", *args, code=1)
        run("launch", *launch, "--offline", "Player", code=1)
        assert (game / "config" / "owned.txt").read_text() == "keep"
    print("PASS isolated managed binding, local Forge overrides, Unicode path, JAR/entrypoint/projection checks and command trust")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("headless", type=Path)
    parser.add_argument("migration", type=Path)
    parser.add_argument("java_home", type=Path, nargs="?")
    options = parser.parse_args()
    jdk = options.java_home or Path(os.environ.get("JAVA_HOME") or Path(shutil.which("javac")).resolve().parents[1])
    test(options.headless.resolve(strict=True), options.migration.resolve(strict=True), jdk.resolve(strict=True))
