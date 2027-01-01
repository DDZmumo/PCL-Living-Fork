#!/usr/bin/env python3
"""Run LF checks in this checkout. Never uploads a release, stamps sources or simulates a hosted runner."""
import argparse
from contextlib import contextmanager
from functools import cache
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time
import zipfile

ROOT = Path(__file__).resolve().parents[1]
LOGS = ROOT / "artifacts/local-ci"
MAIN = "src/WPF/Host/PCLLF.WpfHost.csproj"
MIGRATION = Path("tests/PCLLF.Migration.Tests/PCLLF.Migration.Tests.csproj")
FRONTENDS = {"Modern": "src/WPF/Modern/Main/PCL-Living-Fork.Modern.csproj",
             "Classic": "src/WPF/Classic/Main/PCLLF.Classic.csproj"}
HEADLESS = Path("PCLLF.Headless/PCLLF.Headless.csproj")
FACADE = "tests/PCLLF.Native.Facade.Tests/PCLLF.Native.Facade.Tests.csproj"
BASELINE = "f4aa0fae62c3ee8af24c81e61844c8fdd13c8983"
SHARED = "c774ae4c85fd94e0eaa171db21e78a65870df19b"
STRICT = ("src/Core/PCLLF.Core/PCLLF.Core.csproj", "src/WPF/Shared/ModernCore/PCLLF.WPF.Core.csproj",
          "src/WPF/Modern/Presentation/PCLLF.Presentation.Modern.csproj",
          "modern/BuildResources/ResourceGenerator.csproj", "modern/BuildEvents/filter-task/Lf.Build.Tasks.csproj")
EXPLICIT = ("glass-onboarding-tour", "launch-relaunch", "mmc-launch-replay", "mmc-phase2-launch")
REVIEW = (
    "application-services", "launcher-lifecycle", "launch-dependencies", "launch-process",
    "glass-shell", "glass-window", "glass-context-navigation", "glass-presentation",
    "glass-projection-regressions", "glass-reported-regressions", "glass-modal-lifecycle",
    "theme-transition", "workbench-commands", "account-ui", "glass-account-ui", "instance-login",
    "skin-site-authentication", "skin-library", "updater", "launcher-update-page",
    "shell-navigation", "shell-roundtrip", "about-links", "custom-content-security", "agent-chat-ui", "shell-music-handoff",
    "world-preview", "schematic-preview", "preview-navigation", "terracotta-lobby", "file-tasks",
    "classic-shell", "onboarding-backend", "resource-detail-loader-filters",
    "pack-root-install", "mmc-managed-import", "modpack-update", "resource-updates",
)
SUITES = ("quick", "tools", "migration", "headless", "portable", "architecture", "shells",
          "wpf", "native", "facade", "history", "package")


def run(name, *cmd, env=None):
    log = LOGS / (name + ".log")
    print(f"RUN  {name}", flush=True)
    start = time.monotonic()
    with log.open("wb") as output:
        result = subprocess.run(cmd, stdout=output, stderr=subprocess.STDOUT, env=env)
    if result.returncode:
        print("\n".join(log.read_text(encoding="utf-8", errors="replace").splitlines()[-15:]), file=sys.stderr)
        raise SystemExit(f"FAIL {name} (exit {result.returncode}): {log}")
    print(f"PASS {name} ({time.monotonic() - start:.1f}s)", flush=True)
    return log


def python_test(path, *args):
    return run(Path(path).stem, sys.executable, path, *args)


def configure_sdk(explicit):
    if not explicit and not os.getenv("DOTNET_ROOT") and os.name == "nt":
        # Prefer normal SDK discovery. Some desktop shells expose only SDK 9
        # on PATH and keep the user-installed SDK 10 alongside the editor.
        for home in (Path.home() / ".dotnet", Path.home() / ".codex/tools/dotnet10"):
            if (home / "dotnet.exe").is_file() and any((home / "sdk").glob("10.0.*")):
                explicit = home / "dotnet.exe"
                break
    if explicit:
        binary = Path(explicit).resolve(strict=True)
        if not binary.is_file():
            raise SystemExit("--dotnet requires the SDK executable")
        os.environ["DOTNET_ROOT"] = str(binary.parent)
    if os.getenv("DOTNET_ROOT"):
        os.environ["PATH"] = os.environ["DOTNET_ROOT"] + os.pathsep + os.environ["PATH"]
    if not shutil.which("dotnet"):
        raise SystemExit("Missing .NET 10 SDK. Set DOTNET_ROOT or --dotnet.")
    version = run("sdk", "dotnet", "--version").read_text().strip()
    if not version.startswith("10."):
        raise SystemExit("Use .NET 10 SDK via --dotnet or DOTNET_ROOT")
    if subprocess.check_output(["git", "-C", "MeloongCore", "rev-parse", "HEAD"], text=True).strip() != SHARED:
        raise SystemExit("Check the pinned MeloongCore submodule before testing")


def can_link():
    if os.name != "nt":
        return True
    with tempfile.TemporaryDirectory(prefix="lf-ci-link-") as tmp:
        try:
            (Path(tmp) / "probe").symlink_to(Path(tmp) / "missing")
        except OSError as error:
            if error.winerror != 1314:
                raise
            print("DEFER Windows symlink tests to release CI (WinError 1314).", flush=True)
            return False
    return True


def configure_java():
    for major in (8, 17, 21):
        key = f"PCLLF_MMC_TEST_JAVA{major}"
        if key in os.environ:
            continue
        home = os.getenv(f"JAVA_HOME_{major}_X64")
        if home:
            os.environ[key] = str(Path(home) / "bin/java.exe")
            continue
        # Probe standard installation paths without editing the launcher Java list.
        root = Path(os.environ["ProgramFiles"])
        for vendor in ("Java", "Microsoft", "Eclipse Adoptium"):
            for exe in sorted((root / vendor).glob("*/bin/java.exe"), reverse=True):
                marker = exe.parents[1] / "release"
                if not marker.is_file():
                    continue
                if re.search(rf'^JAVA_VERSION="(?:1\.)?{major}[."]', marker.read_text(errors="replace"), re.M):
                    os.environ[key] = str(exe)
                    break
            if key in os.environ:
                break


def build(project, config, *options, strict=True):
    run(f"{config}-{Path(project).stem}" + ("-link" if "-p:EnableLegacyLink=true" in options else ""),
        "dotnet", "build", project, "-c", config, "-p:ContinuousIntegrationBuild=true",
        "--disable-build-servers", "-nodeReuse:false", "-m:1", "-v:q",
        *(["-warnaserror"] if strict else []), *options)


@cache
def build_migration():
    out = "bin/local-ci/Release/net10.0"
    build(MIGRATION, "Release", f"-p:OutputPath={out}/")
    return ROOT / MIGRATION.parent / out / "PCLLF.Migration.Tests.dll"


@contextmanager
def case_sensitive_fixtures(enabled):
    """Let the unmodified scanner read two distinct files differing only in case on default macOS."""
    if sys.platform != "darwin" or not enabled:
        yield None
        return
    with tempfile.TemporaryDirectory(prefix="lf-fs-probe-") as tmp:
        probe = Path(tmp)
        (probe / "a").touch()
        insensitive = (probe / "A").exists()
    if not insensitive:
        yield None
        return

    # Never format an existing volume. Only the tests receive the temporary
    # mount. Do not recursively clean a directory that might still be mounted.
    private = Path(tempfile.mkdtemp(prefix="lf-fixture-")).resolve()
    image, mount = private / "tests.sparseimage", private / "volume"
    mount.mkdir()
    print("Using a temporary case-sensitive APFS sparse image for fixture data.", flush=True)
    try:
        subprocess.run(["hdiutil", "create", "-quiet", "-size", "8g", "-type", "SPARSE",
                        "-fs", "Case-sensitive APFS", "-volname", private.name, image], check=True)
        subprocess.run(["hdiutil", "attach", "-quiet", "-nobrowse", "-noautoopen",
                        "-mountpoint", mount, image], check=True)
        if not os.path.ismount(mount):
            raise SystemExit("Failed to mount the temporary test volume")
        (mount / "case").touch()
        if (mount / "CASE").exists():
            raise SystemExit("The test volume must be case-sensitive")
        yield dict(os.environ, TMPDIR=str(mount) + os.sep)
    finally:
        if os.path.ismount(mount):
            subprocess.run(["diskutil", "eject", mount], check=True)
        if os.path.ismount(mount):
            raise SystemExit(f"Retaining the test image because the mount is busy: {mount}")
        if mount.exists():
            mount.rmdir()
        image.unlink(missing_ok=True)
        private.rmdir()


def migration(requested, links):
    host = build_migration().with_suffix(".exe" if os.name == "nt" else "")
    groups = requested
    if not groups:
        names = run("migration-registry", host, "--list-groups").read_text(encoding="utf-8").splitlines()
        groups = [n for n in names if not n.startswith("resources (alias for ")]
        if "legacy-java" not in groups or not all(re.fullmatch("[a-z0-9-]+", n) for n in groups):
            raise SystemExit("Unexpected migration registry")
    # The live JVM hand-off fixture has a short process-observation budget.
    # Run it in its own host before the memory- and I/O-heavy archive tests.
    if "legacy-java" in groups:
        run("migration-java", host, "--group", "legacy-java")
    args = [arg for group in groups if group != "legacy-java" for arg in ("--group", group)]
    if args:
        if not links:
            args.insert(0, "--defer-windows-links")
        with case_sensitive_fixtures("keybindings" in groups) as env:
            run("migration-targeted" if requested else "migration", host, *args, env=env)


@cache
def build_headless(config):
    # Both the portable smoke test and the desktop comparison use this build.
    out = f"bin/local-ci/{config}/net10.0"
    build(HEADLESS, config, f"-p:OutputPath={out}/")
    return ROOT / HEADLESS.parent / out / "PCLLF.Headless.dll"


def headless(config):
    dll = build_headless(config)
    home = os.getenv("JAVA_HOME")
    if not home and sys.platform == "darwin":
        home = subprocess.check_output(["/usr/libexec/java_home"], text=True).strip()
    if not home and shutil.which("javac"):
        home = Path(shutil.which("javac")).resolve().parents[1]
    if not home or not (Path(home) / "bin" / ("javac.exe" if os.name == "nt" else "javac")).is_file():
        raise SystemExit("Set JAVA_HOME to a JDK for the isolated game and MMC fixtures")
    for name, args in (("", ()), ("Install", ()), ("Data", ()), ("Game", (home,)), ("Mmc", (build_migration(), home))):
        with case_sensitive_fixtures(not name) as env:
            run(config+"-headless"+("-"+name.lower() if name else ""), sys.executable,
                f"scripts/Test-Headless{name}.py", dll, *args, env=env)


def dotnet_tests(name, config, *args):
    project = f"tests/PCLLF.{name}.Tests/PCLLF.{name}.Tests.csproj"
    build(project, config)
    run(config+"-"+name.lower(), "dotnet", "run", "--project", project, "-c", config, "--no-build", "--", *args)


def native(config, strict):
    # Never copy bin/Release user profiles, saves or credentials into a fixture.
    out = f"bin/local-ci/{config}/net10.0-windows"
    if strict:
        for project in STRICT:
            build(project, "Release" if project.endswith("Lf.Build.Tasks.csproj") else config)
    build(MAIN, config, f"-p:OutputPath={out}/", strict=False)
    main = ROOT / Path(MAIN).parent / out / "LivingPCL.dll"
    if strict:
        for name, project in FRONTENDS.items():
            run(f"{config}-resources-{name}", sys.executable, "modern/BuildResources/tests/Test-NativeResources.py",
                "--main", main.with_name(f"PCLLF.{name}.dll"), "--native-project", project,
                "--generator", f"modern/BuildResources/bin/{config}/net10.0/ResourceGenerator.dll",
                "--dotnet", shutil.which("dotnet"))
        run(config+"-desktop-licenses", sys.executable, "scripts/Check-Licenses.py",
            "--deps", main.with_suffix(".deps.json"))
        dotnet_tests("Updater", config, main, main.with_name("PCLLF.Modern.dll"))
        export = "tests/PCLLF.Mmc.Export.Tests/PCLLF.Mmc.Export.Tests.csproj"
        build(export, config)
        run(config+"-mmc-export", "dotnet", "run", "--project", export, "-c", config, "--no-build")
    return main


def facade(config, main, requested):
    out = f"bin/local-ci/{config}/net10.0-windows"
    build(FACADE, config, f"-p:LauncherMainAssembly={main}", f"-p:OutputPath={out}/", "-p:EnableDefaultPageItems=false")
    exe = ROOT / Path(FACADE).parent / out / "PCLLF.Native.Facade.Tests.exe"
    def registry(flag):
        names = json.loads(subprocess.check_output([exe, flag], text=True))
        if not names or len(set(names)) != len(names) or not all(re.fullmatch("[a-z0-9-]+", n) for n in names):
            raise SystemExit("Invalid facade registry")
        return names
    registered = registry("--list-groups")
    explicit = registry("--list-explicit-groups")
    if (not {"registry-data", "instance-list-scan"}.issubset(registered) or not set(EXPLICIT).issubset(explicit)
            or not set(REVIEW).issubset(registered)):
        raise SystemExit("Missing isolated facade group")
    groups = [n for n in registered if n != "registry-data"] + list(EXPLICIT)
    if requested:
        if not set(requested).issubset(groups):
            raise SystemExit("Unknown or hosted-only group: " + str(set(requested) - set(groups)))
        groups = requested
    configure_java()
    if set(groups).intersection(EXPLICIT):
        for major in (8, 17, 21):
            key = f"PCLLF_MMC_TEST_JAVA{major}"
            if not Path(os.getenv(key, "")).is_file():
                raise SystemExit(f"Set {key} to a Java {major} executable")
    scan_env = None
    if "instance-list-scan" in groups:
        apphost = build_headless(config).with_suffix(".exe")
        if not apphost.is_file():
            raise SystemExit(f"Missing Headless apphost: {apphost}")
        scan_env = dict(os.environ, PCLLF_HEADLESS_EXE=str(apphost))
    failures = []
    for group in groups:
        try:
            run(f"{config}-facade-{group}", exe, "--groups", group,
                env=scan_env if group == "instance-list-scan" else None)
        except SystemExit as error:
            print(error, file=sys.stderr)
            failures.append(group)
    if failures:
        raise SystemExit("Failed facade groups: " + ", ".join(failures))


def shell_matrix(config):
    # Pin both Git objects. No installed launchers, local build outputs or
    # uncommitted files are copied into these clean distributions.
    log = run(config+"-shells", sys.executable, "scripts/Test-ShellMatrix.py", "--config", config)
    if os.name != "nt":
        return
    prefix = "Shell matrix evidence: "
    lines = log.read_text(encoding="utf-8").splitlines()
    folder = Path(next(line[len(prefix):] for line in lines if line.startswith(prefix))).resolve(strict=True)
    if folder.parent != (ROOT / "artifacts/shell-matrix").resolve():
        raise SystemExit("Unexpected shell matrix evidence path")
    summary = json.loads((folder / "matrix.json").read_bytes())
    if summary["configuration"] != config or summary["runtime"] != "win-x64":
        raise SystemExit("Unexpected shell matrix configuration")
    for flavor in ("ModernOnly", "ClassicOnly", "Both"):
        if summary["results"][flavor]["passed"] is not True:
            raise SystemExit("Missing successful distribution: " + flavor)
        run(config+"-workers-"+flavor, sys.executable, "scripts/Test-DesktopWorkers.py",
            folder / flavor / "publish/LivingPCL.exe")


def history(links):
    inventory = LOGS / "source-inventory.baseline.json"
    python_test("scripts/Inventory-Migration.py", "--ref", BASELINE, "--output", inventory)
    if inventory.read_text(encoding="utf-8") != Path("docs/migration/source-inventory.baseline.json").read_text(encoding="utf-8"):
        raise SystemExit("Source inventory differs from the committed LF baseline")
    if links:
        run("path-oracle", "powershell", "-NoProfile", "-File", "scripts/Test-MigrationResourcePaths.ps1",
            "-Mode", "RequireEquivalent", "-ReportPath", LOGS / "resource-paths.json")
    run("fixed-source", "powershell", "-NoProfile", "-File", "scripts/tests/Test-FixedLfSource.ps1")
    for shell in ("powershell", "pwsh"):
        run("vb-"+shell, shell, "-NoProfile", "-File", "scripts/tests/Test-VbCompilerDiscovery.ps1")
    run("historical-credentials", "powershell", "-NoProfile", "-File", "scripts/native-smoke/Test-HistoricalCredentialFailures.ps1")
    run("credential-factories", "pwsh", "-NoProfile", "-File", "scripts/tests/Test-CSharpCredentialFactories.ps1")


def verify_package(folder, config, slim=False):
    label = config + ("-slim" if slim else "-native")
    index = json.loads((folder / ("SlimRelease.Artifacts.json" if slim else "NativeRelease.Artifacts.json")).read_bytes())
    files = {item["role"]: folder / item["fileName"] for item in index["artifacts"]}
    roles = {"slim-exe", "slim-zip"} if slim else {"native-exe", "native-zip", "legacy-bridge", "checksums"}
    if (set(files) != roles or len(index["artifacts"]) != len(roles) or len(set(files.values())) != len(roles)
            or any(file.parent != folder or file.is_symlink() for file in files.values())):
        raise SystemExit("Unexpected release artifact roles or paths")
    sums = (folder / "SHA256SUMS.txt").read_text(encoding="utf-8").splitlines()
    if sums != [item["sha256"] + "  " + item["fileName"] for item in index["artifacts"] if item["role"] != "checksums"]:
        raise SystemExit("Unexpected or missing package checksums")
    exe = files["slim-exe" if slim else "legacy-bridge"]
    payload = folder / "publish/LivingPCL.exe" if slim else files["native-exe"]

    def digest(stream):
        result = hashlib.sha256()
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            result.update(block)
        return result.hexdigest()

    for item in index["artifacts"]:
        path = files[item["role"]]
        if path.parent != folder or path.stat().st_size != item["bytes"]:
            raise SystemExit("Unexpected package entry " + item["role"])
        with path.open("rb") as stream:
            if digest(stream) != item["sha256"]:
                raise SystemExit("Package checksum mismatch: " + item["role"])
    with payload.open("rb") as stream:
        expected = digest(stream)
    with zipfile.ZipFile(files["slim-zip" if slim else "native-zip"]) as archive:
        if archive.namelist() != [exe.name] or expected != index["nativePayloadSha256"]:
            raise SystemExit("Unexpected archive entry or native-payload identity")
        with archive.open(exe.name) as stream:
            if digest(stream) != expected:
                raise SystemExit("ZIP contains a different installer")
    run(label+"-payload", "dotnet", "scripts/native-smoke/bin/Release/net10.0/NativeSmokeFixture.dll",
        "--frontends", "Both", "--bridge", exe, payload)
    managed = Path(MAIN).parent / "bin" / config / "net10.0-windows/win-x64"
    run(label+"-licenses", sys.executable, "scripts/Check-Licenses.py", "--deps", managed / "LivingPCL.deps.json")
    return payload


def package(config, credential_runtime=None):
    build("scripts/native-smoke/NativeSmokeFixture.csproj", "Release")
    runtime = ("-CredentialRuntimePath", credential_runtime) if credential_runtime else ()
    with tempfile.TemporaryDirectory(prefix="lf-pack-") as temp:
        directory = Path(temp) / "native"
        run(config+"-package", "pwsh", "-NoProfile", "-File", "scripts/Build-Release.ps1",
            "-Configuration", config, "-OutputPath", directory)
        payload = verify_package(directory, config)
        managed = Path(MAIN).parent / "bin" / config / "net10.0-windows/win-x64"
        run(config+"-credentials", "pwsh", "-NoProfile", "-File", "scripts/tests/Test-NativeBuildCredentials.ps1",
            "-ManagedMainPath", managed / "LivingPCL.dll", "-NativeExecutablePath", payload, "-KeylessBuild", *runtime)
        run(config+"-bridge", "pwsh", "-NoProfile", "-File", "scripts/tests/Test-BridgePayloadIdentity.ps1",
            "-BridgeBuildScript", "scripts/Build-UpdateBridge.ps1", "-NativePayloadPath", payload,
            "-ManagedPayloadPath", managed / "LivingPCL.dll", "-UnbundledAppHostPath", managed / "LivingPCL.exe",
            "-ForeignManagedPath", f"modern/BuildResources/bin/{config}/net10.0/ResourceGenerator.dll",
            "-NativeInspectorProject", "scripts/native-update-inspector/NativeUpdateInspector.csproj",
            "-NativeUpdaterSource", "src/Shared/Desktop/Main/Modules/ModernBundleIdentity.cs", "-EvidenceRoot", Path(temp) / "identity")
        if config == "Release":
            run("Release-slim", "pwsh", "-NoProfile", "-File", "scripts/Build-Release.ps1",
                "-Configuration", config, "-Slim", "-OutputPath", Path(temp) / "slim")
            verify_package(Path(temp) / "slim", config, slim=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--suite", action="append", choices=(*SUITES, "avalonia", "avalonia-desktop", "review", "all"), help="Repeat to combine. Default: quick")
    parser.add_argument("--config", choices=["Debug", "Release", "both"])
    parser.add_argument("--dotnet", help="Path to the .NET 10 dotnet executable")
    parser.add_argument("--x64-dotnet", type=Path,
                        help="Optional x64 .NET runtime to read the Windows x64 credential module on another CPU architecture")
    parser.add_argument("--group", action="append", help="Select migration group (repeatable)")
    parser.add_argument("--facade-group", action="append", help="Select isolated Main group (repeatable)")
    args = parser.parse_args()
    os.chdir(ROOT)
    if sys.platform == "darwin":
        # macOS sets TMPDIR under /var (a symlink to /private/var). Use the
        # physical temp root for fixtures without weakening product link checks.
        os.environ["TMPDIR"] = str(Path(tempfile.gettempdir()).resolve()) + os.sep
        tempfile.tempdir = None
    LOGS.mkdir(parents=True, exist_ok=True)
    os.environ.update(PYTHONUTF8="1", PYTHONDONTWRITEBYTECODE="1", MSBUILDDISABLENODEREUSE="1",
                      DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_USE_MSBUILD_SERVER="0", DOTNET_NOLOGO="1",
                      PCL_NATIVE_REPOSITORY_ROOT=str(ROOT), PCLLF_GLASS_INTERACTIVE="0")
    # Let each PowerShell edition resolve its own built-in modules. A PS7
    # PSModulePath passed through Python can shadow Windows PowerShell 5.1.
    for key in ("PCL_MS_CLIENT_ID", "PCL_CURSEFORGE_API_KEY", "PYTHONOPTIMIZE", "PSModulePath", "PCLLF_MAP_BENCHMARK"):
        os.environ.pop(key, None)
    suites = set(args.suite or ())
    if args.group:
        suites.add("migration")
    if args.facade_group:
        suites.add("facade")
    if not suites:
        suites.add("quick")
    if "review" in suites:
        if len(suites) != 1 or args.group or args.facade_group:
            parser.error("Run --suite review separately")
        suites = {"quick", "tools", "migration", "headless", "portable", "architecture", "shells", "wpf", "native", "facade"}
        args.facade_group = [*REVIEW, *EXPLICIT]
    if "all" in suites:
        if args.group or args.facade_group:
            parser.error("Do not narrow --suite all with individual groups")
        suites = set(SUITES)
    config = args.config or ("both" if "all" in (args.suite or []) else "Release")
    configs = ["Release", "Debug"] if config == "both" else [config]
    if suites - {"tools", "quick"}:
        if os.name != "nt" and suites - {"quick", "migration", "headless", "portable", "architecture", "shells", "tools", "package", "avalonia"}:
            parser.error("Use Windows for WPF, Main and historical checks")
        configure_sdk(args.dotnet)
    if suites & {"quick", "tools"}:
        if (LOGS / "python").is_dir():
            os.environ["PYTHONPATH"] = os.pathsep.join(filter(None, (str(LOGS / "python"), os.getenv("PYTHONPATH"))))
        run("yaml", sys.executable, "-c", "import yaml")
    if "quick" in suites:
        for script in ("Check-Documentation", "Check-GlassControls", "Check-Licenses", "tests/Test-MainCiGates", "Test-CnbMirror", "Test-CnbTrigger"):
            python_test(f"scripts/{script}.py")
    if "tools" in suites:
        for script in ("Test-MigrationSelection", "Test-Documentation", "Test-MmcAudit", "Test-ShellMatrix", "Test-DesktopWorkers"):
            python_test(f"scripts/tests/{script}.py")
        python_test("scripts/tests/Test-NativeUpgradeQualification.py", "--junction-fallback")
    link_groups = {"resource-paths", "resource-files", "resources", "mmc-backend", "local-data", "personal-options", "keybindings"}
    needs_links = "history" in suites or ("migration" in suites and (not args.group or bool(link_groups.intersection(args.group))))
    links = not needs_links or can_link()
    if "migration" in suites:
        migration(args.group, links)
    if "history" in suites:
        history(links)
    if suites & {"avalonia", "avalonia-desktop"}:
        run("avalonia-layout", sys.executable, "scripts/Check-AvaloniaLayout.py")
    for cfg in configs:
        if suites & {"avalonia", "avalonia-desktop"}:
            run(cfg+"-avalonia-build", "dotnet", "build", "src/Avalonia/PCLLF.Avalonia.slnx", "-c", cfg,
                "-p:ShouldUnsetParentConfigurationAndPlatform=false")
        if "avalonia" in suites:
            run(cfg+"-avalonia-tests", "dotnet", "test", "tests/Avalonia/Backend", "-c", cfg, "--no-build")
        if "avalonia-desktop" in suites:
            run(cfg+"-avalonia-desktop", "dotnet", "run", "--project", "tests/Avalonia/Windows", "-c", cfg, "--no-build")
        if "headless" in suites:
            headless(cfg)
        if "portable" in suites:
            for name in ("Agent", "WorldPreview"):
                dotnet_tests(name, cfg)
        if "wpf" in suites:
            dotnet_tests("Modern.Wpf", cfg, ROOT)
            dotnet_tests("WpfHost", cfg)
        main_dll = None
        if suites & {"native", "facade"}:
            main_dll = native(cfg, "native" in suites)
            if "facade" in suites:
                facade(cfg, main_dll, args.facade_group)
            if "native" in suites:
                build(MAIN, cfg, "-p:EnableLegacyLink=true", f"-p:OutputPath=bin/local-ci-link/{cfg}/net10.0-windows/", strict=False)
        if "architecture" in suites:
            desktop = ("--desktop", main_dll.parent) if main_dll else ()
            run(cfg+"-architecture", sys.executable, "scripts/Check-SharedArchitecture.py",
                "--config", cfg, "--headless", build_headless(cfg), *desktop)
        if "shells" in suites:
            shell_matrix(cfg)
        if "package" in suites:
            package(cfg, args.x64_dotnet)
    status = "PASS" if links else "PASS local subset (Windows symlink checks deferred)"
    print(status + ": " + ", ".join(sorted(suites)) + f" (logs: {LOGS})")


if __name__ == "__main__":
    main()
