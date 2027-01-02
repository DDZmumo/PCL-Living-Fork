#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Cross-build isolated WPF host distributions from HEAD. Never starts the launcher."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import posixpath
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile
from urllib.parse import unquote
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
HOST = "LivingPCL"
MACHINES = {"win-x64": 0x8664, "win-arm64": 0xAA64, "win-x86": 0x014C}
SHARED = "PCLLF.Wpf.Shared"
MODERN = ("PCLLF.Modern", "PCLLF.Presentation", "PCLLF.WPF.Core")
CLASSIC = ("PCLLF.Classic", "PCLLF.Classic.Presentation", "PCLLF.Classic.WPF.Core")
FLAVORS = {"ModernOnly": MODERN, "ClassicOnly": CLASSIC, "Both": MODERN + CLASSIC}
PROJECTS = {
    HOST: "src/WPF/Host/PCLLF.WpfHost.csproj",
    SHARED: "src/WPF/Shared/HostContracts/PCLLF.Wpf.Shared.csproj",
    MODERN[0]: "src/WPF/Modern/Main/PCL-Living-Fork.Modern.csproj",
    CLASSIC[0]: "src/WPF/Classic/Main/PCLLF.Classic.csproj",
}
# src/Core, modern/BuildResources, modern/ThirdParty and modern/Java are
# common inputs. The root presentation and src/WPF/Shared/ModernCore trees contain
# shared sources as well. The modern WPF project itself is private.
PRIVATE = {MODERN: ("src/WPF/Modern/Main", "src/WPF/Modern/Presentation", "src/WPF/Shared/ModernCore/PCLLF.WPF.Core.csproj"),
           CLASSIC: ("src/WPF/Classic", "src/WPF/Shared/ClassicCore", "classic")}
INSPECTOR = "scripts/shared-architecture/SharedArchitecture.csproj"
MSBUILD = ("-m:1", "-nr:false", "-v:q", "--nologo", "-p:NuGetInteractive=false")


def family(name):
    for group in PRIVATE:
        if any(name.casefold() == item.casefold() for item in group):
            return group
    return ()


def path_family(path):
    path = path.replace("\\", "/").casefold()
    for group, roots in PRIVATE.items():
        if any(path == root.casefold() or path.startswith(root.casefold() + "/") for root in roots):
            return group
    return ()


def omitted(flavor):
    return [path for group, paths in PRIVATE.items() if group[0] not in FLAVORS[flavor] for path in paths]


def archive_commit(folder):
    """Freeze both object IDs up front. Never copy working files, caches or launcher profiles."""
    head = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    link = subprocess.check_output(["git", "ls-tree", head, "--", "MeloongCore"], cwd=ROOT, text=True)
    if not link.startswith("160000 commit "):
        raise ValueError("Expected a pinned MeloongCore gitlink")
    shared = link.split()[2]
    for repo, commit, name in [(ROOT, head, "source"), (ROOT / "MeloongCore", shared, "shared")]:
        result = subprocess.run(["git", "archive", "--format=tar", "--output", folder / (name + ".tar"), commit],
                                cwd=repo, stdin=subprocess.DEVNULL, stderr=subprocess.PIPE)
        if result.returncode:
            raise ValueError(f"Cannot export {repo.name}@{commit}. Check git submodule update --init. "
                             + result.stderr.decode(errors="replace"))
    return head, shared


def extract(folder, source, flavor):
    for name, base in [("source", source), ("shared", source / "MeloongCore")]:
        with tarfile.open(folder / (name + ".tar")) as archive:
            for entry in archive:
                if entry.isdir():
                    continue
                path = Path(entry.name)
                if (not entry.isfile() or path.is_absolute() or ".." in path.parts
                        or "\\" in entry.name or ":" in entry.name):
                    raise ValueError(f"Unexpected Git archive member {entry.name}")
                if any(p.casefold() in {"bin", "obj", "artifacts", ".git", ".minecraft"} for p in path.parts):
                    continue
                group = path_family((base / path).relative_to(source).as_posix())
                if group and group[0] not in FLAVORS[flavor]:
                    continue
                target = base / path
                target.parent.mkdir(parents=True, exist_ok=True)
                with archive.extractfile(entry) as data, target.open("xb") as out:
                    shutil.copyfileobj(data, out)
    check_absent(source, flavor)


def check_absent(source, flavor):
    for path in omitted(flavor):
        if (source / path).exists():
            raise ValueError(f"{flavor} snapshot contains a forbidden input: {path}")


def run(source, log, *args):
    print("RUN ", log.parent.name, log.stem, flush=True)
    with log.open("wb") as out:
        out.write((subprocess.list2cmdline(["dotnet", *args]) + "\n").encode())
        out.flush()
        result = subprocess.run(["dotnet", *args], cwd=source, stdin=subprocess.DEVNULL,
                                stdout=out, stderr=subprocess.STDOUT)
    if result.returncode:
        lines = log.read_text(encoding="utf-8", errors="replace").splitlines()
        errors = [line for line in lines if "error " in line.lower()]
        raise ValueError(f"{log.name} failed ({result.returncode})\n" + "\n".join(errors[:12] or lines[-12:]))


def inspect(source, mode, files):
    helper = Path(INSPECTOR).parent / "bin/Release/net10.0/SharedArchitecture.dll"
    data = json.dumps([str(file) for file in files]).encode()
    result = subprocess.run(["dotnet", helper, mode], cwd=source, input=data,
                            stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    if result.returncode:
        raise ValueError("Metadata inspection failed: " + result.stderr.decode(errors="replace"))
    entries = json.loads(result.stdout)
    if len(entries) != len(files):
        raise ValueError("Incomplete metadata inspection")
    return entries


def inputs(source):
    """Read the items collected by ShellMatrix.targets at CoreCompile, including generated XAML."""
    projects = {}
    for path in sorted(source.rglob("*.csproj.shell-items")):
        lines = path.read_text(encoding="utf-8-sig").splitlines()
        if not lines:
            raise ValueError(f"Empty MSBuild capture: {path}")
        kind, project, name, output, target = lines[0].split("|")
        if kind != "Project" or name in projects:
            raise ValueError(f"Unexpected or duplicate MSBuild result: {path}")
        items = []
        for line in lines[1:]:
            item, full, link, logical, origin = line.split("|")
            file = Path(full)
            if item == "ReferencePath" and not file.is_relative_to(source):
                # Framework and NuGet files may be external. A shell DLL may never come from there.
                if family(file.stem) or file.stem in (HOST, SHARED):
                    raise ValueError(f"{name} resolved a shell from outside its snapshot: {file}")
                continue
            relative = file.relative_to(source).as_posix()
            declared = Path(origin).relative_to(source).as_posix() if Path(origin).is_relative_to(source) else ""
            items.append((item, relative, link.replace("\\", "/"), logical.replace("\\", "/"), declared))
        projects[name] = {
            "project": Path(project).relative_to(source).as_posix(), "output": output,
            "target": Path(target).relative_to(source).as_posix(), "items": items,
        }
    if not projects:
        raise ValueError("No MSBuild inputs captured. Check the ShellMatrix.targets import.")
    return projects


def reachable(graph, root):
    seen, queue = set(), [root]
    while queue:
        name = queue.pop()
        if name not in seen:
            seen.add(name)
            queue.extend(graph.get(name, []))
    return seen


def audit_graph(graph, flavor, label, errors):
    lower = {name.casefold(): {dep.casefold() for dep in deps} for name, deps in graph.items()}
    for name in graph:
        group = FLAVORS[flavor] if name == HOST else family(name)
        disallowed = set(MODERN + CLASSIC).difference(group)
        if name != HOST:
            disallowed.add(HOST)
        deps = reachable(lower, name.casefold())
        for dep in sorted(disallowed):
            if dep.casefold() in deps:
                errors.append(f"{label}: {name} reaches forbidden {dep}")
    live = reachable(lower, HOST.casefold())
    for name in (SHARED, MODERN[0], CLASSIC[0]):
        if (name == SHARED or name in FLAVORS[flavor]) and name.casefold() not in live:
            errors.append(f"{label}: {HOST} does not reach {name}")


def project_graph(projects, flavor, errors):
    names = {project["project"]: name for name, project in projects.items()}
    graph = {}
    for name, project in projects.items():
        refs = set()
        for kind, file, _, _, declared in project["items"]:
            if kind == "ProjectReference":
                if file not in names:
                    errors.append(f"{name}: missing MSBuild capture for {file}")
                else:
                    refs.add(names[file])
            elif kind == "ReferencePath":
                refs.add(Path(file).stem)
            for path in (file, declared):
                owner = path_family(path)
                if owner and owner != family(name):
                    if (name == HOST and path == file and kind in ("ProjectReference", "ReferencePath")
                            and owner[0] in FLAVORS[flavor]):
                        continue
                    errors.append(f"{name}: {kind} uses private input {path}")
        graph[name] = sorted(refs)
    audit_graph(graph, flavor, "MSBuild", errors)
    return graph


def resource_key(path):
    return unquote(path).replace("\\", "/").lstrip("/").casefold()


def manifest_keys(metadata):
    return {name.casefold(): {resource_key(key) for group, keys in entry["Resources"].items()
                             if group.casefold().endswith(".g.resources") for key in keys}
            for name, entry in metadata.items()}


def expected_resource(project, item):
    kind, path, link, logical, _ = item
    if kind not in ("Page", "ApplicationDefinition", "Resource"):
        return None
    key = logical or link or Path(path).relative_to(Path(project["project"]).parent).as_posix()
    return resource_key(Path(key).with_suffix(".baml").as_posix() if kind != "Resource" else key)


# Check final C# user strings (including compiler-folded names) and the XAML
# actually used by WPF. A CLR namespace like PCLLF.Presentation.Controls
# alone says nothing about which assembly defines it.
SHELL_TYPE = re.compile(r"(?<![\w.])(PCLLF\.(?:Modern|Classic))(?=\.\w)", re.I)
SHELL_NAME = re.compile(r"(?<![\w.])(" + "|".join(map(re.escape, MODERN + CLASSIC))
                        + r")(?=\.dll\b|[;,'\"\s]|$)", re.I)
RESOURCE_PATH = r"[\w%./+-]+\.(?:baml|xaml|png|jpe?g|ico|gif|webp|bmp|ttf|otf|txt|json)"
PACK = re.compile(r"(?:pack://application:,,,/(?:([\w.-]+)(?:;[\w.]+)*;component/)?"
                  r"|/([\w.-]+)(?:;[\w.]+)*;component/)(" + RESOURCE_PATH + r")\b", re.I)
LOAD = re.compile(r"\b(?:Assembly\s*\.\s*(?:Load|LoadFrom|LoadFile|UnsafeLoadFrom)"
                  r"|\w+\s*\.\s*(?:LoadFromAssemblyPath|LoadFromAssemblyName|LoadFromStream))\s*\(")


def check_literal(value, name, origin, flavor, keys, errors):
    allowed = FLAVORS[flavor] if name == HOST else family(name)
    for pattern in (SHELL_NAME, SHELL_TYPE):
        for match in pattern.finditer(unquote(value)):
            assembly = match[1]
            if family(assembly)[0] not in allowed:
                errors.append(f"{origin}: {name} uses forbidden assembly name {assembly}")
    for match in PACK.finditer(value):
        target = match[1] or match[2] or HOST
        if target.casefold() not in keys and not family(target) and target.casefold() != HOST.casefold():
            continue  # external assembly or a historical URI prefix translated by the compatibility layer
        key = resource_key(match[3])
        found = keys.get(target.casefold(), set())
        if key not in found and not (key.endswith(".xaml") and key[:-5] + ".baml" in found):
            errors.append(f"{origin}: {name} cannot resolve {match[0]} in {target}.g.resources")


def audit_resources(source, projects, metadata, flavor, errors):
    keys = manifest_keys(metadata)
    for name, entry in metadata.items():
        project = projects[name]
        actual = keys[name.casefold()]
        expected_keys = set()
        scan_loaders = (any(member.startswith(("System.Reflection.Assembly::Load", "System.Reflection.Assembly::UnsafeLoad"))
                            for member in entry["Members"])
                        or "System.Runtime.Loader.AssemblyLoadContext" in entry["TypeReferences"])
        for item in project["items"]:
            kind, path, _, logical, _ = item
            expected = expected_resource(project, item)
            if expected:
                expected_keys.add(expected)
                if expected not in actual:
                    errors.append(f"{name}: {path} is missing from .g.resources as {expected}")
            if kind == "EmbeddedResource" and logical and logical not in entry["Resources"]:
                errors.append(f"{name}: missing manifest resource {logical} from {path}")
            if (expected or kind in ("Content", "EmbeddedResource")) and path.casefold().endswith(".xaml"):
                for event, element in ET.iterparse(source / path, ("start-ns", "end")):
                    if event == "start-ns":
                        check_literal(element[1], name, path, flavor, keys, errors)
                        continue
                    if element.text:
                        check_literal(element.text, name, path, flavor, keys, errors)
                    for attr, value in element.attrib.items():
                        if (attr in ("Source", "Icon", "UriSource", "ImageSource", "FallbackSource")
                                and re.fullmatch(RESOURCE_PATH, value, re.I)):
                            if value.startswith("/"):
                                value = "pack://application:,,," + value
                            elif expected:
                                key = posixpath.normpath(posixpath.join(posixpath.dirname(expected), value))
                                value = f"/{name};component/{key}"
                        check_literal(value, name, path, flavor, keys, errors)
            if scan_loaders and kind == "Compile" and path.casefold().endswith(".cs"):
                code = (source / path).read_text(encoding="utf-8-sig", errors="replace")
                for call in LOAD.finditer(code):
                    # Computed assembly names/paths can evade a literal scan. Review such
                    # loaders explicitly rather than silently accepting an unknown target.
                    args = code[call.end():]
                    if not re.match(r'\s*"(?!LivingPCL(?:\.dll)?")[^"]+"\s*[,)]', args, re.I):
                        line = code.count("\n", 0, call.start()) + 1
                        errors.append(f"{path}:{line}: review dynamic assembly load {call[0]}")
        for extra in sorted(actual - expected_keys):
            errors.append(f"{name}: unexpected .g.resources key {extra}")
        for literal in entry["ShellLiterals"]:
            check_literal(literal, name, "compiled C# literal", flavor, keys, errors)
    return {name: len(values) for name, values in keys.items()}


def dependency_graph(deps, flavor, runtime, errors):
    target = deps["runtimeTarget"]["name"]
    if not target.endswith("/" + runtime):
        errors.append(f"LivingPCL.deps.json has wrong runtime target {target}")
    graph, assets = {}, set()
    for package, item in deps["targets"][target].items():
        name = package.split("/")[0].removesuffix(".Reference")
        graph.setdefault(name, set()).update(dep.removesuffix(".Reference") for dep in item.get("dependencies", {}))
        assets.update(Path(path).name for path in item.get("runtime", {}))
    for package in deps["libraries"]:
        name = package.split("/")[0].removesuffix(".Reference")
        if family(name) and family(name)[0] not in FLAVORS[flavor]:
            errors.append(f"LivingPCL.deps.json lists forbidden library {package}")
    for name in (HOST, SHARED, *MODERN, *CLASSIC):
        if ((name + ".dll") in assets) != (name in (HOST, SHARED, *FLAVORS[flavor])):
            errors.append(f"LivingPCL.deps.json: unexpected runtime asset selection for {name}")
    audit_graph(graph, flavor, "LivingPCL.deps.json", errors)
    return {name: sorted(deps) for name, deps in graph.items()}


def sha256(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def audit_binaries(publish, binaries, references, flavor, errors):
    needed = (HOST, SHARED, *FLAVORS[flavor])
    pe_graph = {}
    for file, entry in zip(binaries, references):
        if entry is None:  # Native library
            continue
        name = entry["Name"]
        pe_graph.setdefault(name, set()).update(entry["References"])
        if family(name) and (family(name)[0] not in needed or file != publish / (name + ".dll")):
            errors.append(f"Unexpected assembly {name} in {file.relative_to(publish)}")
    audit_graph(pe_graph, flavor, "PE AssemblyRef", errors)
    for name in needed:
        if name not in pe_graph or not (publish / (name + ".dll")).is_file():
            errors.append(f"Missing published assembly {name}.dll")


def verify(source, output, flavor, runtime):
    publish = output / "publish"
    errors = []
    projects = inputs(source)
    graph = project_graph(projects, flavor, errors)
    needed = (HOST, SHARED, *FLAVORS[flavor])
    for name in needed:
        if name not in projects:
            errors.append(f"MSBuild omitted {name}")
        elif name in PROJECTS and projects[name]["project"] != PROJECTS[name]:
            errors.append(f"{name} must be built by {PROJECTS[name]}")
    if projects.get(HOST, {}).get("output") != "WinExe":
        errors.append(f"Expected {HOST} WinExe")
    for name in MODERN + CLASSIC:
        if name not in needed and name in projects:
            errors.append(f"Unexpected project built for {flavor}: {name}")
        if name in projects and projects[name]["output"] != "Library":
            errors.append(f"{name} must be a library")
    files = sorted(file for file in publish.rglob("*") if file.is_file())
    for file in files:
        for name in set(MODERN + CLASSIC).difference(needed):
            if file.name.casefold().startswith(name.casefold() + "."):
                errors.append(f"Unexpected {flavor} file: {file.relative_to(publish)}")
    exe = (publish / "LivingPCL.exe").read_bytes()
    header = int.from_bytes(exe[60:64], "little")
    if (not exe.startswith(b"MZ") or exe[header:header + 4] != b"PE\0\0"
            or int.from_bytes(exe[header + 4:header + 6], "little") != MACHINES[runtime]
            or b"LivingPCL.dll\0" not in exe):
        errors.append(f"Expected a {runtime} Windows apphost bound to LivingPCL.dll")
    config = json.loads((publish / "LivingPCL.runtimeconfig.json").read_bytes())["runtimeOptions"]
    if not any(f["name"] == "Microsoft.WindowsDesktop.App" for f in config.get("frameworks", [])):
        errors.append("LivingPCL.runtimeconfig.json does not select the Windows Desktop framework")
    deps = json.loads((publish / "LivingPCL.deps.json").read_bytes())
    deps_graph = dependency_graph(deps, flavor, runtime, errors)

    binaries = [file for file in files if file.suffix.casefold() in (".dll", ".exe")]
    references = inspect(source, "references", binaries)
    audit_binaries(publish, binaries, references, flavor, errors)

    # Inspect every product in the host's project graph, excluding build-only generators.
    products = sorted(name for name in set(projects).intersection(reachable(graph, HOST) | set(needed))
                      if (publish / (name + ".dll")).is_file())
    for name in set(projects).intersection(reachable(graph, HOST)).difference(products):
        errors.append(f"Missing project output {name}.dll")
    product_files = [publish / (name + ".dll") for name in products]
    details = inspect(source, "metadata", product_files)
    metadata = {}
    for name, file, entry in zip(products, product_files, details):
        if not entry or entry["Name"] != name:
            raise ValueError(f"PE identity mismatch: {file}")
        if sha256(file) != sha256(source / projects[name]["target"]):
            errors.append(f"Published assembly differs from {name} MSBuild output")
        metadata[name] = entry
    resources = audit_resources(source, projects, metadata, flavor, errors)
    errors = sorted(set(errors))
    evidence = {
        "flavor": flavor, "excluded": omitted(flavor), "projects": projects,
        "msbuild": graph, "dependencies": deps_graph,
        "files": {file.relative_to(publish).as_posix(): sha256(file) for file in files},
        "assemblies": {file.relative_to(publish).as_posix(): data for file, data in zip(binaries, references)},
        "manifests": {name: entry["Resources"] for name, entry in metadata.items()},
        "resourceKeys": resources,
        "shellLiteralsChecked": {name: len(entry["ShellLiterals"]) for name, entry in metadata.items()},
        "errors": errors,
    }
    write_json(output / "inspection.json", evidence)
    if errors:
        raise ValueError(f"{len(errors)} isolation violation(s). See inspection.json\n" + "\n".join(errors[:12]))
    return {"assemblies": products, "publishedFiles": len(files), "resourceKeys": sum(resources.values())}


def write_json(path, data):
    path.write_text(json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def test_flavor(args, flavor, scratch, source, output):
    output.mkdir()
    extract(scratch, source, flavor)
    if not (source / PROJECTS[HOST]).is_file():
        raise ValueError(f"HEAD is missing the independent host {PROJECTS[HOST]}")
    options = [PROJECTS[HOST], "-c", args.configuration, *MSBUILD, "-p:EnableWindowsTargeting=true",
               f"-p:ShellFlavor={flavor}", f"-p:RuntimeIdentifier={args.runtime}", "-p:SelfContained=false",
               f"-p:CustomAfterMicrosoftCommonTargets={source / 'scripts/ShellMatrix.targets'}"]
    if flavor == "Both":
        default = json.loads(subprocess.check_output([
            "dotnet", "msbuild", PROJECTS[HOST], "-nologo", "-nr:false", "-p:EnableWindowsTargeting=true",
            f"-p:Configuration={args.configuration}", f"-p:RuntimeIdentifier={args.runtime}",
            "-getProperty:ShellFlavor", "-getItem:ProjectReference"], cwd=source, stdin=subprocess.DEVNULL))
        references = [Path(item["FullPath"]).relative_to(source).as_posix()
                      for item in default["Items"]["ProjectReference"]]
        value = default["Properties"]["ShellFlavor"]
        write_json(output / "default.json", {"ShellFlavor": value, "ProjectReference": references})
        if value != "Both" or any(PROJECTS[group[0]] not in references for group in PRIVATE):
            raise ValueError("The default host must select Both and reference both entry projects")
    run(source, output / "build.log", "build", *options)
    # The resource generator is a nested MSBuild invocation even during publish.
    # --no-build propagates NoBuild to that project and breaks generation.
    run(source, output / "publish.log", "publish", *options, "--no-restore", "-o", output / "publish")
    check_absent(source, flavor)
    run(source, output / "inspector.log", "build", INSPECTOR, "-c", "Release", *MSBUILD)
    return verify(source, output, flavor, args.runtime)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--flavor", choices=FLAVORS, action="append", help="repeat to select a subset (default all)")
    parser.add_argument("--configuration", "--config", choices=("Release", "Debug", "Snapshot"), default="Release")
    parser.add_argument("--runtime", choices=MACHINES, default="win-x64")
    parser.add_argument("--dotnet", type=Path, help="path to the .NET 10 SDK executable")
    parser.add_argument("--output", type=Path, default=ROOT / "artifacts/shell-matrix",
                        help="parent for a fresh directory containing publish output, logs and JSON evidence")
    args = parser.parse_args()
    if args.dotnet:
        if not args.dotnet.is_file() or args.dotnet.name.casefold() not in {"dotnet", "dotnet.exe"}:
            parser.error("--dotnet requires the SDK executable")
        os.environ["DOTNET_ROOT"] = str(args.dotnet.resolve(strict=True).parent)
    if os.environ.get("DOTNET_ROOT"):
        os.environ["PATH"] = os.environ["DOTNET_ROOT"] + os.pathsep + os.environ["PATH"]
    for key in list(os.environ):
        if key.lower() in {"shellflavor", "generatedcredentialsource", "credentialintermediateoutputpath", "lfofficialrelease",
                            "outputpath", "baseoutputpath", "outdir", "baseintermediateoutputpath", "intermediateoutputpath"}:
            del os.environ[key]
    os.environ.update(GIT_TERMINAL_PROMPT="0", GIT_NO_LAZY_FETCH="1", DOTNET_CLI_UI_LANGUAGE="en",
                      DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1")
    sdk = subprocess.check_output(["dotnet", "--version"], cwd=ROOT, text=True).strip()
    if not sdk.startswith("10."):
        raise ValueError("Select the .NET 10 SDK with --dotnet or DOTNET_ROOT")
    args.output.mkdir(exist_ok=True, parents=True)
    run_dir = Path(tempfile.mkdtemp(prefix="run-", dir=args.output.resolve()))
    print("Shell matrix evidence:", run_dir, flush=True)
    with tempfile.TemporaryDirectory(prefix="lf-") as temp:
        scratch = Path(temp).resolve()
        head, shared = archive_commit(scratch)
        print(f"Testing only committed files at {head} with MeloongCore {shared}", flush=True)
        outcomes = {}
        summary = {"commit": head, "MeloongCore": shared, "sdk": sdk, "configuration": args.configuration,
                   "runtime": args.runtime, "windowsUiExecuted": False, "results": outcomes}
        for flavor in dict.fromkeys(args.flavor or FLAVORS):
            try:
                # Never leave another flavor's compiled tree beside the active build.
                with tempfile.TemporaryDirectory(prefix="lf-src-") as stage:
                    result = test_flavor(args, flavor, scratch, Path(stage).resolve(), run_dir / flavor)
                outcomes[flavor] = {"passed": True, **result}
                print(f"PASS {flavor}: {result['publishedFiles']} files, {result['resourceKeys']} WPF keys", flush=True)
            except (OSError, ValueError, KeyError, ET.ParseError, subprocess.CalledProcessError) as error:
                outcomes[flavor] = {"passed": False, "error": str(error)}
                print(f"FAIL {flavor}: {error}", file=sys.stderr, flush=True)
            write_json(run_dir / "matrix.json", summary)
    return 0 if all(result["passed"] for result in outcomes.values()) else 1


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        sys.exit(f"FAIL shell matrix: {error}")
