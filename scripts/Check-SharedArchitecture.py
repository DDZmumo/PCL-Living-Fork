#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Build and audit the portable product graph, then exercise it inside the actual CLI process."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]
HEADLESS = "PCLLF.Headless"
WINDOWS = "PCLLF.Platform.Windows"
PROJECTS = {
    "MeloongCore": "MeloongCore/Shared/MeloongCore.csproj",
    "PCLLF.MMCC.Core": "src/Core/PCLLF.MMCC.Core/PCLLF.MMCC.Core.csproj",
    "PCLCS": "src/Core/PCLLF.Core/PCLLF.Core.csproj",
    "PCLLF.WorldPreview.Core": "src/Components/WorldPreview/Core/PCLLF.WorldPreview.Core.csproj",
    "SchematicKit.Core": "src/Components/SchematicKit/Core/SchematicKit.Core.csproj",
    "PCLLF.Agent.Core": "src/Core/PCLLF.Agent.Core/PCLLF.Agent.Core.csproj",
    WINDOWS: "src/Shared/Platform/Windows/PCLLF.Platform.Windows.csproj",
    HEADLESS: "src/Headless/PCLLF.Headless.csproj",
}
FRIENDS = {
    "PCLCS": {"PCLLF.Migration.Tests"},
    "PCLLF.WorldPreview.Core": {"PCLLF.WorldPreview.Tests", "PCLLF.WorldPreview.Wpf"},
}
# Use names after MSBuild/NuGet evaluation, including aliases, private references and transitive assets.
DESKTOP = re.compile(
    r"(^|[._-])(wpf|winforms|windowsforms|windowsdesktop|avalonia|presentation|main)([._-]|$)|"
    r"^(windowsbase|reachframework|presentationcore|presentationframework|presentationui|uiautomation|"
    r"system\.windows($|\.)|system\.xaml|system\.drawing\.common|microsoft\.windowsdesktop|"
    r"livingpcl|plain craft launcher 2|pcl-living-fork|pcllf\.(classic|modern)|schematickit$)", re.I)
UI_TYPE = re.compile(
    r"(?<![\w.])(?:System\.Windows|System\.Xaml|Avalonia|Presentation|Main(?=\.)|LivingPCL|MeloongCore\.Wpf|"
    r"PCLLF\.(?:Classic|Modern|Presentation|Wpf|WorldPreview\.Wpf)|PCL\.(?:FrmMain|ModLoader|ModLaunch|ModMinecraft))\b", re.I)
PLATFORM_TYPE = re.compile(
    r"\b(?:WindowsLauncherPlatform|WindowsChildProcessJobObject|NativeMemoryOptimizer|"
    r"LegacySettingsRegistryStore|PCLLF\.Platform\.(?:Windows|Linux|MacOS))\b", re.I)
# Legacy host adapters still exist under PCLCS. Shared application commands and
# shell contracts cannot gain UI scheduler parameters, even inside generic wrappers.
DISPATCH_API = re.compile(
    r"System\.Threading\.SynchronizationContext|System\.(Action|Func).\d+<System\.Action[>,]|"
    r"::(get_|set_)?(Dispatch(er|Wait)?|RunInUi(Wait)?|UiWait|VerifyUiAccess|UiBusy)\b", re.I)


def require(condition, message):
    if not condition:
        raise ValueError(message)


def run(*command, **options):
    result = subprocess.run(command, capture_output=True, **options)
    if result.returncode:
        sys.stderr.buffer.write(result.stderr)
        sys.stderr.buffer.write(result.stdout[-3000:])
        raise ValueError(f"exit {result.returncode} running {command[:3]}")
    return result.stdout


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def dependency(name, origin):
    # Only extract the package/assembly identity. Local checkout directory names,
    # package hashes and incidental strings in runtime configuration are not edges.
    name = name.replace("\\", "/").split("/")[-1].split(",")[0].strip()
    name = re.sub(r"\.(dll|exe|csproj)$", "", name, flags=re.I)
    require(not DESKTOP.search(name), f"{origin} -> desktop dependency {name}")
    require(not re.match(r"^PCLLF\.Platform\.(Windows|Linux|MacOS)\b", name, re.I),
            f"{origin} -> concrete platform dependency {name}")


def graph(data, owner):
    for item in data["libraries"]:
        name = item.split("/")[0]
        if name != owner:
            dependency(name, owner)
    for target in data["targets"].values():
        for entry, metadata in target.items():
            name = entry.split("/")[0]
            if name != owner:
                dependency(name, owner)
            for key in ("dependencies", "frameworkReferences", "compile", "runtime", "runtimeTargets"):
                for reference in metadata.get(key, {}):
                    if reference != owner + ".dll":
                        dependency(reference, f"{owner} -> {entry} ({key})")


def framework_file(item):
    # .NETCore.App.Ref and NETStandard.Library include unused WindowsBase/System.Windows
    # facades on Unix. Real references to them remain forbidden in the emitted IL.
    return (item.get("FrameworkReferenceName") == "Microsoft.NETCore.App" or
            item.get("NuGetPackageId") == "NETStandard.Library" and item.get("Facade") == "true")


def check_project(name, props, items):
    expected = "netstandard2.0" if name == "MeloongCore" else "net10.0"
    require(props["AssemblyName"] == name and props["OutputType"] == ("Exe" if name == HEADLESS else "Library"),
            f"{name} identity or output type changed")
    # Microsoft.Common.CurrentVersion assigns a legacy Windows 7 moniker even on
    # Unix for netstandard2.0. The submodule's emitted PE must still be portable.
    require(props["TargetFramework"] == expected and not props["TargetFrameworks"] and
            (name == "MeloongCore" or not props["TargetPlatformIdentifier"]),
            f"{name} must target plain {expected}")
    for flag in ("UseWPF", "UseWindowsForms"):
        require(props[flag].lower() in ("", "false"), f"{name} enabled {flag}")
    for kind in ("FrameworkReference", "PackageReference", "Reference", "ReferencePath"):
        for item in items[kind]:
            if framework_file(item):
                continue
            dependency(item["Identity"], f"{name} {kind}")
            for key in ("HintPath", "FusionName", "NuGetPackageId"):
                if key in item:
                    dependency(item[key], f"{name} {kind}")
    for item in items["ProjectReference"]:
        path = Path(item["FullPath"]).resolve().relative_to(ROOT).as_posix()
        require(path in PROJECTS.values() and path not in (PROJECTS[HEADLESS], PROJECTS[WINDOWS]),
                f"{name} -> disallowed project {path}")
    require({i["Identity"] for i in items["InternalsVisibleTo"]} <= FRIENDS.get(name, set()),
            f"{name} expanded friend access")


def source_hashes(name, items):
    directory = ROOT / "src" / "Core" / "PCLLF.Core" / "Source" if name == "PCLCS" else (ROOT / PROJECTS[name]).parent
    hashes = {}
    for item in items["Compile"]:
        source = Path(item["FullPath"]).resolve()
        relative = source.relative_to(ROOT)
        if "obj" in relative.parts:
            continue
        require(source.is_relative_to(directory), f"{name} compiles foreign source: {relative}")
        hashes[relative.as_posix()] = hashlib.sha256(source.read_bytes()).hexdigest().upper()
    require(hashes, f"{name} has no product sources")
    return hashes


def product(name, config):
    # Keep the evaluated compiler inputs and the DLL from the same MSBuild invocation.
    # Use a separate output root so a caller's CLI/desktop distribution is never rebuilt in place.
    data = json.loads(run("dotnet", "msbuild", PROJECTS[name], "-restore", "-t:Build", "-nologo", "-v:q",
                          "-nr:false", "-m:1", f"-p:Configuration={config}", "-p:ContinuousIntegrationBuild=true",
                          f"-p:OutputPath=bin/shared-architecture/{config}/",
                          "-getProperty:AssemblyName,TargetFramework,TargetFrameworks,TargetPlatformIdentifier,"
                          "UseWPF,UseWindowsForms,TargetPath,ProjectAssetsFile,OutputType",
                          "-getItem:ProjectReference,FrameworkReference,PackageReference,Reference,ReferencePath,"
                          "Compile,InternalsVisibleTo", cwd=ROOT))
    props, items = data["Properties"], data["Items"]
    check_project(name, props, items)
    assets = read(Path(props["ProjectAssetsFile"]))
    graph(assets, name)
    package_dlls = {Path(item["FullPath"]) for item in items["ReferencePath"]
                    if not framework_file(item) and
                    item.get("ReferenceSourceTarget") != "ProjectReference"}
    for target in assets["targets"].values():
        for key, item in target.items():
            if item["type"] != "package":
                continue
            runtime = set(item.get("runtime", {}))
            runtime.update(path for path, info in item.get("runtimeTargets", {}).items()
                           if info.get("assetType") == "runtime")
            for asset in runtime:
                if asset.lower().endswith(".dll"):
                    package = assets["libraries"][key]["path"]
                    file = next((Path(root) / package / asset for root in assets["packageFolders"]
                                 if (Path(root) / package / asset).is_file()), None)
                    require(file, f"{name} missing runtime asset {key}/{asset}")
                    package_dlls.add(file)
    dll = Path(props["TargetPath"])
    graph(read(dll.with_suffix(".deps.json")), name)
    return dll, source_hashes(name, items), package_dlls


def build_tool(project, config, *options):
    project = ROOT / project
    run("dotnet", "build", project, "-c", config, "-m:1", "-nr:false", "-v:q", "-warnaserror", *options, cwd=ROOT)
    return project.parent / "bin" / config / "net10.0" / (project.stem + ".dll")


def inspect(tool, mode, files):
    paths = [str(path) for path in files]
    rows = json.loads(run("dotnet", tool, mode, input=json.dumps(paths).encode("utf-8"), cwd=ROOT))
    require(len(paths) == len(rows), "Incomplete inspection")
    return rows


def check_sources(name, documents, expected):
    sources = {}
    for file, digest in documents.items():
        if file.startswith("/_/"):
            relative = file[3:]
            if name == "MeloongCore":
                relative = "MeloongCore/" + relative
        else:
            relative = Path(file).resolve().relative_to(ROOT).as_posix()
        sources[relative] = digest
    changed = sorted(path for path in expected.keys() | sources.keys() if expected.get(path) != sources.get(path))
    require(not changed, f"{name} stale or unexpected source in product PDB: {changed[:5]}")


def check_api(name, row):
    for signature in row["PublicApi"]:
        require(not UI_TYPE.search(signature), f"{name} exposes a UI type: {signature}")
        if name != WINDOWS:
            require(not PLATFORM_TYPE.search(signature), f"{name} exposes a platform type: {signature}")
        if name != "PCLCS" or signature.startswith(("PCLCS.Applications.", "PCLCS.Shell.", "PCLCS.Platform.")):
            require(not DISPATCH_API.search(signature), f"{name} exposes a UI scheduler: {signature}")
    for item in row["Types"] + row["TypeReferences"]:
        require(not UI_TYPE.search(item), f"{name} uses a presentation type: {item}")
        if name != WINDOWS:
            require(not PLATFORM_TYPE.search(item), f"{name} uses a platform implementation: {item}")
    for member in row["Members"]:
        require(not member.startswith(("System.Threading.Tasks.TaskScheduler::FromCurrentSynchronizationContext",
                                      "System.Threading.SynchronizationContext::SetSynchronizationContext",
                                      "System.Threading.SynchronizationContext::Send",
                                      "System.Threading.SynchronizationContext::Post")),
                f"{name} depends on a synchronization context: {member}")
    require(not any(m.startswith("System.Reflection.Assembly::Load") for m in row["Members"]),
            f"{name} cannot load product implementations by reflection")
    # LivingPCL is also the product/file name. Keep plain branding strings independent
    # of type names and pack URIs that would load a desktop module.
    for value in row["ShellLiterals"]:
        # CallerFilePath emits the platform project's own source names into IL.
        # Exempt only exact paths from that assembly's matched portable PDB.
        if name == WINDOWS and value.replace('\\', "/") in row.get("Sources", {}):
            continue
        require(not re.search(r"pack://|;component/|System\.Windows\.|Avalonia\.|PresentationFramework|"
                              r"src[/\\]Shared[/\\]Platform[/\\]Windows[/\\]|"
                              r"PCLLF\.(?:Modern|Classic|Presentation|Wpf|Platform\.Windows)|,\s*LivingPCL\b", value, re.I),
                f"{name} contains a desktop binding literal")


def check_binary(name, row, config, sources):
    require(row and row["Name"] == name, f"Wrong assembly for {name}")
    expected = ".NETStandard,Version=v2.0" if name == "MeloongCore" else ".NETCoreApp,Version=v10.0"
    require(row.get("TargetFrameworkAttribute") == expected and "TargetPlatformAttribute" not in row,
            f"{name} has a platform-specific or incorrect target")
    require(row.get("AssemblyConfigurationAttribute") == config, f"{name} was not built for {config}")
    require(set(row["Friends"]) <= FRIENDS.get(name, set()), f"{name} expanded assembly friend access")
    for reference in row["References"]:
        dependency(reference, name)
        require(reference != HEADLESS, f"{name} -> Headless")
        # The pinned netstandard dependency still has its own Registry adapter.
        if name not in (WINDOWS, "MeloongCore"):
            require(reference not in ("Microsoft.Win32.Registry", "System.Security.Principal.Windows",
                                      "System.Security.Cryptography.ProtectedData"),
                    f"{name} directly uses a Windows implementation: {reference}")
    check_api(name, row)
    check_sources(name, row["Sources"], sources)
    if name == HEADLESS:
        required = {"LauncherSession::.ctor", "AccountRequests::AuthorizeOffline", "InstanceCatalogService::Scan",
                    "InstanceInstaller::Prepare", "InstanceInstaller::Apply", "InstalledGameService::LaunchAsync", "JavaCatalog::ReadAsync",
                    "DependencyReview::Inspect", "WorkspaceBackups::Restore", "CrashReportService::AnalyzeAsync"}
        missing = {"PCLCS.Applications." + api for api in required} - set(row["Members"])
        require(not missing and "PCLCS" in row["References"], f"Headless missing product service bindings: {sorted(missing)}")


def check_dependencies(tool, libraries):
    files = sorted(libraries)
    for file, row in zip(files, inspect(tool, "references", files)):
        dependency(file.name, "dependency file")
        if row:  # A runtime bundle can also contain native assets.
            dependency(row["Name"], file.name)
            for reference in row["References"]:
                dependency(reference, row["Name"])
    print(f"PASS inspected {len(files)} resolved compile/runtime dependencies")


def check_desktop(tool, directory, manifest, owned_types):
    # Neither the WPF host nor its plugins may compile a second copy of the
    # shared session. Verify real MemberRef and TypeRef entries, not source names.
    modules = ["LivingPCL"] + [name for name in ("PCLLF.Modern", "PCLLF.Classic") if name in manifest]
    rows = inspect(tool, "metadata", [directory / (name + ".dll") for name in modules])
    session = "PCLCS.Applications.LauncherSession"
    for name, row in zip(modules, rows):
        require(row and row["Name"] == name, f"Wrong desktop module for {name}")
        duplicate = sorted(owned_types.intersection(row["Types"]))
        require(not duplicate, f"{name} embeds product types: {duplicate[:5]}")
        if name != "LivingPCL":
            require("PCLCS" in row["References"] and session in row["TypeReferences"] and
                    any(m.startswith(session + "::") for m in row["Members"]),
                    f"{name} is not bound to the product session")
    require(any(any(m.startswith(session + "::") for m in row["Members"]) for row in rows),
            "Desktop composition does not use the product session")
    # Restrict the traversal to references reachable from a neutral assembly.
    # A WPF app ships desktop libraries beside the same business DLLs.
    edges = {row["Name"]: row["References"] for row in
             inspect(tool, "references", sorted(directory.glob("*.dll"))) if row}
    pending = set(PROJECTS) - {HEADLESS}
    visited = set()
    while pending:
        current = pending.pop()
        if current in visited:
            continue
        visited.add(current)
        for reference in edges.get(current, ()):
            dependency(reference, f"desktop output {current}")
            if reference in edges:
                pending.add(reference)
    print("PASS desktop product bindings in " + ", ".join(modules))


def distribution(tool, directory, config, sources, desktop=False):
    entry = "LivingPCL" if desktop else HEADLESS
    deps = read(directory / (entry + ".deps.json"))
    manifest = {key.split("/")[0] for key in deps["libraries"]}
    if desktop:
        expected = set(PROJECTS) - {HEADLESS}
    else:
        graph(deps, entry)
        options = read(directory / (HEADLESS + ".runtimeconfig.json"))["runtimeOptions"]
        require(options["tfm"] == "net10.0" and options.get("framework", {}).get("name") == "Microsoft.NETCore.App"
                and not options.get("frameworks") and not options.get("includedFrameworks"),
                "Headless requires a non-portable runtime")
        expected = {HEADLESS, "PCLCS", "PCLLF.MMCC.Core", "MeloongCore", "PCLLF.WorldPreview.Core", "SchematicKit.Core"}
        expected |= manifest & set(PROJECTS)
        # Also catch an undeclared UI or replacement dependency copied after build.
        check_dependencies(tool, set(directory.rglob("*.dll")))
    require(expected <= manifest, f"{entry} missing product dependencies: {sorted(expected - manifest)}")
    files = [directory / (name + ".dll") for name in sorted(expected)]
    rows = inspect(tool, "shared", files)
    for file, row in zip(files, rows):
        check_binary(file.stem, row, config, sources[file.stem])
    owned = {t for row in rows if row["Name"] != HEADLESS for t in row["Types"]
             if t.startswith(("PCLCS.", "PCLLF.", "SchematicKit.", "MeloongCore."))}
    if desktop:
        check_desktop(tool, directory, manifest, owned)
    else:
        cli = next(row for row in rows if row["Name"] == HEADLESS)
        require(owned.isdisjoint(cli["Types"]), "Headless embeds product business types")
    core_id = next(row["Mvid"] for row in rows if row["Name"] == "PCLCS")
    print(f"PASS {entry} distribution checked against {len(files)} product PDBs, PCLCS {core_id}")
    return core_id


def runtime_proof(dll, config, mvid):
    hook = build_tool("scripts/tests/shared-architecture/RuntimeProof.csproj", config, f"-p:ProductDirectory={dll.parent}")
    with tempfile.TemporaryDirectory(prefix="pcllf-architecture-") as tmp:
        root = Path(tmp).resolve()
        home = root / "profile"
        home.mkdir()
        env = dict(os.environ, DOTNET_STARTUP_HOOKS=str(hook), PCLLF_ARCH_TEST_ROOT=str(root))
        for key in ("HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "TMP", "TEMP", "TMPDIR",
                    "XDG_CONFIG_HOME", "XDG_CACHE_HOME", "XDG_DATA_HOME", "DOTNET_CLI_HOME"):
            env[key] = str(home)
        for key in ("DISPLAY", "WAYLAND_DISPLAY", "PCL_MS_CLIENT_ID", "PCL_CURSEFORGE_API_KEY"):
            env.pop(key, None)
        with zipfile.ZipFile(root / "local.zip", "w") as archive:
            archive.writestr("local.json", json.dumps({"id": "local", "clientVersion": "1.20.1", "type": "release",
                                                       "mainClass": "example.Main", "libraries": []}))
            archive.writestr("local.jar", b"fixture")
        catalog = json.loads(run("dotnet", dll, "scan", "--root", root / "game", cwd=root, env=env, timeout=30))
        proof = read(root / "proof.json")
        require(Path(proof["entry"]).resolve() == dll and Path(proof["core"]).resolve() == dll.parent / "PCLCS.dll"
                and proof["id"] == mvid, "The CLI ran different product binaries")
        for name in proof["loaded"]:
            dependency(name, "loaded by Headless")
        require(len(catalog["instances"]) == 1 and catalog["instances"][0]["state"] == 1 and
                catalog["selectedId"] == catalog["instances"][0]["id"] == str(root / "game/versions/local"),
                "The real Headless entry did not observe the committed product fixture")
    print("PASS actual CLI, account replacement, install, scan, launch cancellation and cleanup without a UI context")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--config", default="Release", choices=("Release", "Debug"))
    parser.add_argument("--headless", type=Path, help="Also verify and run this existing PCLLF.Headless.dll with symbols")
    parser.add_argument("--desktop", type=Path, action="append", default=[],
                        help="Check an unbundled LivingPCL output directory with symbols, repeatable")
    args = parser.parse_args()
    os.environ.update(DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1", MSBUILDDISABLENODEREUSE="1")
    tool = build_tool("scripts/shared-architecture/SharedArchitecture.csproj", args.config)
    print(run(sys.executable, ROOT / "scripts/tests/Test-SharedArchitecture.py", "--inspector", tool).decode().strip())
    products, sources, packages = {}, {}, set()
    for name in PROJECTS:
        products[name], sources[name], dependencies = product(name, args.config)
        packages.update(dependencies)
    rows = inspect(tool, "shared", products.values())
    for name, row in zip(products, rows):
        check_binary(name, row, args.config, sources[name])
        linked = ", ".join(sorted(set(PROJECTS) & set(row["References"]))) or "no product references"
        print(f"PASS {name}: {len(sources[name])} sources, {len(row['PublicApi'])} API signatures, {linked}")
    check_dependencies(tool, packages)
    dll = args.headless.resolve(strict=True) if args.headless else products[HEADLESS]
    require(dll.name == HEADLESS + ".dll", f"Expected a built {HEADLESS}.dll")
    mvid = distribution(tool, dll.parent, args.config, sources)
    runtime_proof(dll, args.config, mvid)
    for directory in args.desktop:
        distribution(tool, directory.resolve(strict=True), args.config, sources, desktop=True)


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError, subprocess.TimeoutExpired) as error:
        raise SystemExit(f"FAIL shared architecture: {error}")
