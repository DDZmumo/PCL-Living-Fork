#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Inventory Phase 1 C# boundaries in the checkout. Use --semantic to also compile and classify imports with the installed .NET SDK."""
from __future__ import annotations

import argparse
from collections import Counter, defaultdict
import csv
from hashlib import sha256
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
OUTPUT = ROOT / "artifacts/phase1/boundaries"
PROJECTS = {
    "core": "src/Core/PCLLF.Core/PCLLF.Core.csproj",
    "windows": "src/Shared/Platform/Windows/PCLLF.Platform.Windows.csproj",
    "host": "src/WPF/Host/PCLLF.WpfHost.csproj",
    "shared-wpf": "src/WPF/Shared/HostContracts/PCLLF.Wpf.Shared.csproj",
    "modern-main": "src/WPF/Modern/Main/PCL-Living-Fork.Modern.csproj",
    "classic-main": "src/WPF/Classic/Main/PCLLF.Classic.csproj",
    "modern-wpf": "src/WPF/Shared/ModernCore/PCLLF.WPF.Core.csproj",
    "classic-wpf": "src/WPF/Shared/ClassicCore/PCLLF.Classic.WPF.Core.csproj",
    "modern-presentation": "src/WPF/Modern/Presentation/PCLLF.Presentation.Modern.csproj",
    "classic-presentation": "src/WPF/Classic/Presentation/PCLLF.Classic.Presentation.csproj",
}
SCOPES = (
    "src/Core/PCLLF.Core/Source", "src/Shared/Platform/Windows", "src/Shared/Desktop",
    "src/Shared/WindowsGraphics", "src/Shared/Presentation/Shell", "src/WPF/Host", "src/WPF/Shared/HostContracts", "src/WPF/Modern/Main/Modules", "src/WPF/Classic/Main/Modules",
    "src/WPF/Modern/Main/Application", "src/WPF/Classic/Main/Application",
    "src/WPF/Shared/ModernCore", "src/WPF/Shared/ClassicCore", "presentation", "classic/presentation",
    "src/WPF/Modern/Presentation", "src/WPF/Classic/Presentation",
)

# Use the SDK's own parser. In particular, a regex over lines would miscount multi-variable
# fields, inactive #if branches, comments, strings and expressions inside interpolated strings.
INSPECTOR = r"""
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
string[] prefixes = ["FrmMain", "Page", "Dispatcher", "RunInUi", "DispatchWait", "MyMsgBox", "Hint"];
string[] imports = ["System.Windows", "MeloongCore.Wpf", "PCLLF.WPF", "Microsoft.Win32",
                    "System.Runtime.InteropServices", "Avalonia"];
foreach (var input in JsonSerializer.Deserialize<Input[]>(Console.In.ReadToEnd())!) {
    var options = CSharpParseOptions.Default.WithPreprocessorSymbols(input.Defines);
    var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(input.Path), options, input.Path);
    foreach (var error in tree.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error))
        throw new InvalidDataException(input.Project + ": " + error);
    void Emit(SyntaxToken token, string kind, string name, string detail = "") {
        var pos = tree.GetLineSpan(token.Span).StartLinePosition;
        var owner = token.Parent!.AncestorsAndSelf().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault();
        var method = token.Parent.AncestorsAndSelf().OfType<BaseMethodDeclarationSyntax>().FirstOrDefault();
        string member = method switch {
            MethodDeclarationSyntax m => m.Identifier.ValueText,
            ConstructorDeclarationSyntax c => c.Identifier.ValueText,
            _ => token.Parent.AncestorsAndSelf().OfType<PropertyDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText ?? ""
        };
        Console.WriteLine(JsonSerializer.Serialize(new object[] {input.Project, input.Path, pos.Line + 1,
            pos.Character + 1, kind, name, owner?.Identifier.ValueText ?? "", member, detail}));
    }
    var root = tree.GetRoot();
    var namespaces = new Dictionary<(SyntaxNode Scope, string Target), int>();
    foreach (var node in root.DescendantNodes()) {
        if (node is UsingDirectiveSyntax use) {
            string target = Compact(use.NamespaceOrType).Replace("global::", "");
            var ns = imports.FirstOrDefault(p => target == p || target.StartsWith(p + ".", StringComparison.Ordinal));
            if (ns == null && !use.DescendantTokens().Any(t => Prefix(t.ValueText) != null)) continue;
            string detail = use.Alias?.Name.Identifier.ValueText ?? "";
            if (use.Alias == null && use.StaticKeyword.RawKind == 0 && use.GlobalKeyword.RawKind == 0) {
                var key = (use.Parent!, target);
                if (!namespaces.TryAdd(key, tree.GetLineSpan(use.Span).StartLinePosition.Line + 1))
                    detail = "same-target-as-line " + namespaces[key];
            }
            Emit(use.UsingKeyword, "import", target, detail);
        } else if (node is FieldDeclarationSyntax f && f.Modifiers.Any(SyntaxKind.StaticKeyword)
                   && !f.Modifiers.Any(SyntaxKind.ConstKeyword)) {
            string kind = f.Modifiers.Any(SyntaxKind.ReadOnlyKeyword) ? "static-readonly" : "static-field";
            foreach (var v in f.Declaration.Variables)
                Emit(v.Identifier, kind, v.Identifier.ValueText, Compact(f.Declaration.Type));
        } else if (node is AttributeSyntax a) {
            var name = a.Name.GetLastToken();
            if (name.ValueText is "DllImport" or "DllImportAttribute" or "LibraryImport" or "LibraryImportAttribute") {
                var lib = a.ArgumentList?.Arguments.FirstOrDefault()?.Expression;
                Emit(name, "pinvoke", name.ValueText.Replace("Attribute", ""),
                     lib is LiteralExpressionSyntax literal ? literal.Token.ValueText : "<expression>");
            }
        }
    }
    foreach (var token in root.DescendantTokens()) {
        if (!token.IsKind(SyntaxKind.IdentifierToken)) continue;
        var prefix = Prefix(token.ValueText);
        if (prefix == null || token.Parent!.FirstAncestorOrSelf<UsingDirectiveSyntax>() != null) continue;
        var parent = token.Parent;
        // Report syntactic context only. A delegate binding is not a call or a UI type proof.
        string context = parent.Kind().ToString();
        if (parent is SimpleNameSyntax) {
            bool called = parent.Parent is InvocationExpressionSyntax ||
                parent.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax } access && access.Name == parent ||
                parent.Parent is MemberBindingExpressionSyntax { Parent: InvocationExpressionSyntax };
            context = called ? "invocation" : "reference";
        }
        Emit(token, prefix, token.ValueText, context);
    }
}
string? Prefix(string value) => prefixes.FirstOrDefault(p => value.StartsWith(p, StringComparison.Ordinal));
static string Compact(SyntaxNode node) => string.Concat(node.DescendantTokens().Select(t => t.Text));
record Input(string Path, string Project, string[] Defines);
"""


OBSERVER = r"""
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

// Loaded only for the opt-in audit. Read the actual compilation after source generators
// have run, so aliases, generated code and conditional imports match the product build.
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ImportObserver : DiagnosticAnalyzer {
    private static readonly DiagnosticDescriptor Failure = new("LFAUD001", "Import audit failed",
        "{0}", "Build", DiagnosticSeverity.Error, true);
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Failure];
    public override void Initialize(AnalysisContext context) {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationAction(Collect);
    }
    private static void Collect(CompilationAnalysisContext context) {
        var build = context.Compilation;
        var token = context.CancellationToken;
        // Command-line trees can have DocumentationMode.None, which disables the hidden
        // CS8019 diagnostic. Reparse the exact compiler inputs for this audit only.
        var trees = build.SyntaxTrees.Select(t => CSharpSyntaxTree.ParseText(t.GetText(token),
            ((CSharpParseOptions)t.Options).WithDocumentationMode(DocumentationMode.Parse), t.FilePath, token));
        build = CSharpCompilation.Create(build.AssemblyName, trees, build.References, (CSharpCompilationOptions)build.Options);
        var diagnostics = build.GetDiagnostics(token);
        var error = diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        if (error != null) {
            context.ReportDiagnostic(Diagnostic.Create(Failure, Location.None, error.ToString()));
            return;
        }
        var marks = diagnostics.Where(d => d.Id is "CS8019" or "CS0105" or "CS8933")
            .ToLookup(d => d.Location.SourceTree);
        var rows = new List<object[]>();
        foreach (var tree in build.SyntaxTrees) {
            var evidence = marks[tree].ToArray();
            foreach (var item in tree.GetRoot(token).DescendantNodes().OfType<UsingDirectiveSyntax>()) {
                var pos = tree.GetLineSpan(item.UsingKeyword.Span).StartLinePosition;
                var codes = evidence.Where(d => item.Span.Contains(d.Location.SourceSpan.Start))
                    .Select(d => d.Id).Distinct().Order().ToArray();
                rows.Add([Path.GetFullPath(tree.FilePath), pos.Line+1, pos.Character+1, codes]);
            }
        }
        File.WriteAllText(Path.Combine(__OUTPUT__, build.AssemblyName + ".json"), JsonSerializer.Serialize(rows));
    }
}
"""


def run(*command, data=None):
    return subprocess.run(command, cwd=ROOT, input=data, encoding="utf-8", check=True, stdout=subprocess.PIPE).stdout


def sdk_paths(explicit):
    if explicit:
        dotnet = Path(explicit).resolve(strict=True)
    else:
        homes = [Path(os.environ["DOTNET_ROOT"])] if os.getenv("DOTNET_ROOT") else []
        if not homes and os.name == "nt":
            homes = [Path.home() / ".dotnet", Path.home() / ".codex/tools/dotnet10"]
        binary = "dotnet.exe" if os.name == "nt" else "dotnet"
        dotnet = next((home / binary for home in homes if (home / binary).is_file()
                       and any((home / "sdk").glob("10.0.*"))), shutil.which("dotnet"))
    if not dotnet:
        raise SystemExit("Set DOTNET_ROOT or --dotnet to use the repository's .NET 10 SDK")
    version = run(dotnet, "--version").strip()
    for line in run(dotnet, "--list-sdks").splitlines():
        if line.startswith(version + " [") and version.startswith("10."):
            return dotnet, Path(line.split("[", 1)[1].removesuffix("]")) / version
    raise SystemExit(f"Expected .NET 10 SDK, got {version}")


def scope(path):
    if path.endswith(".cs") and not {"bin", "obj"}.intersection(path.lower().split("/")):
        return next((s for s in SCOPES if path.startswith(s + "/")), None)
    return None


def inventory(dotnet, configuration):
    def paths(*args):
        found = run("git", "ls-files", "-z", *args, "--", *SCOPES).split("\0")
        return {p for p in found if scope(p) and (ROOT / p).is_file()}

    files = {p: "tracked" for p in paths("--cached")}
    files.update({p: "untracked" for p in paths("--others", "--exclude-standard")})
    projects = {}
    links = defaultdict(dict)
    for name, project in PROJECTS.items():
        raw = run(dotnet, "msbuild", project, "-nologo", "-nr:false", f"-p:Configuration={configuration}",
                  "-getItem:Compile", "-getProperty:DefineConstants,AssemblyName")
        result = json.loads(raw)
        defines = result["Properties"]["DefineConstants"].replace(",", ";").split(";")
        projects[name] = {"path": project, "assembly": result["Properties"]["AssemblyName"],
                          "defines": sorted({s.strip() for s in defines if s.strip()})}
        for item in result["Items"]["Compile"]:
            full = Path(item["FullPath"])
            if not full.is_relative_to(ROOT):
                continue
            path = full.relative_to(ROOT).as_posix()
            if not scope(path):
                continue
            if not full.is_file():
                raise SystemExit(f"{name}: missing Compile input {path}")
            files.setdefault(path, "ignored-compile")
            links[path][name] = item.get("Link", "").replace("\\", "/")
    return files, projects, links


def compile_tool(dotnet, sdk, dll, code, *, kind="exe"):
    roslyn = sdk / "Roslyn/bincore"
    config = roslyn / "csc.runtimeconfig.json"
    version = json.loads(config.read_text(encoding="utf-8"))["runtimeOptions"]["framework"]["version"]
    refs = sdk.parents[1] / "packs/Microsoft.NETCore.App.Ref" / version / "ref/net10.0"
    if not refs.is_dir():
        raise SystemExit(f"Missing .NET reference pack: {refs}")
    source = dll.with_suffix(".cs")
    source.write_text(code, encoding="utf-8")
    libs = [roslyn / "Microsoft.CodeAnalysis.dll", roslyn / "Microsoft.CodeAnalysis.CSharp.dll"]
    subprocess.run([dotnet, roslyn / "csc.dll", "-nologo", "-noconfig", "-nullable:enable",
                    f"-target:{kind}", f"-out:{dll}", *(f"-r:{p}" for p in [*refs.glob("*.dll"), *libs]),
                    source], cwd=ROOT, check=True)
    if kind == "exe":
        for lib in libs:
            shutil.copyfile(lib, dll.parent / lib.name)
    return config


def semantic_imports(dotnet, sdk, configuration, projects, hits, destination):
    """Observe actual Csc inputs, including the final markup and source-generated trees."""
    import xml.etree.ElementTree as xml
    result = {}
    with tempfile.TemporaryDirectory(dir=destination) as temp:
        directory = Path(temp)
        observer = directory / "ImportObserver.dll"
        source = OBSERVER.replace("__OUTPUT__", json.dumps(str(directory)))
        compile_tool(dotnet, sdk, observer, source, kind="library")
        targets = directory / "Audit.targets"
        project = xml.Element("Project")
        condition = " Or ".join(f"'$(MSBuildProjectName)' == '{Path(p).stem}'" for p in PROJECTS.values())
        group = xml.SubElement(project, "ItemGroup", Condition=condition)
        xml.SubElement(group, "Analyzer", Include=str(observer))
        xml.SubElement(group, "CustomAdditionalCompileInputs", Include=str(targets))
        xml.ElementTree(project).write(targets, encoding="utf-8")
        log = destination / "semantic-build.log"
        with log.open("wb") as stream:
            process = subprocess.run([dotnet, "build", PROJECTS["host"], "-c", configuration,
                *([] if os.name == "nt" else ["-p:EnableWindowsTargeting=true", "-p:RuntimeIdentifier=win-x64"]),
                "--disable-build-servers", "-m:1", "-v:q", "-p:UseSharedCompilation=false",
                "-p:RunAnalyzers=true", "-p:ContinuousIntegrationBuild=true",
                f"-p:CustomAfterMicrosoftCommonTargets={targets}",
                f"-p:OutputPath=bin/phase1-audit/{configuration}/net10.0-windows/"],
                cwd=ROOT, stdout=stream, stderr=subprocess.STDOUT)
        if process.returncode:
            raise SystemExit(f"Build/semantic check failed. See {log}")
        for name, info in projects.items():
            report = directory / (info["assembly"] + ".json")
            if not report.is_file():
                raise SystemExit(f"{name}: compiler observer did not run. See {log}")
            rows = json.loads(report.read_text(encoding="utf-8"))
            for full, line, column, codes in rows:
                source = Path(full)
                if not source.is_relative_to(ROOT):
                    continue
                key = (name, source.relative_to(ROOT).as_posix(), line, column)
                if key in result:
                    raise SystemExit(f"Ambiguous import {key}")
                if "CS0105" in codes or "CS8933" in codes:
                    usage = "duplicate"
                elif "CS8019" in codes:
                    usage = "unused"
                else:
                    usage = "used"
                result[key] = (usage, "|".join(codes))
    rows = []
    for (path, line, column, kind, target, _, _, detail), owners in sorted(hits.items()):
        if kind != "import":
            continue
        for name in sorted(owners):
            key = name, path, line, column
            if key not in result:
                raise SystemExit(f"Cannot bind import {key}. See {log}")
            usage, codes = result[key]
            rows.append([name, path, line, column, target, detail, usage, codes])
    totals = Counter(row[-2] for row in rows)
    if not totals["unused"] or not totals["used"]:
        raise SystemExit("Expected used and unused imports; verify compiler diagnostics before reporting.")
    return rows, {"projectImports": len(rows), "usage": totals,
                  "byProject": {name: Counter(row[-2] for row in rows if row[0] == name) for name in projects}}


def inspect(dotnet, sdk, inputs, destination):
    with tempfile.TemporaryDirectory(dir=destination) as tmp:
        dll = Path(tmp) / "Inventory.dll"
        config = compile_tool(dotnet, sdk, dll, INSPECTOR)
        output = run(dotnet, "exec", "--runtimeconfig", config, dll, data=json.dumps(inputs))
    hits = defaultdict(set)
    for line in output.splitlines():
        project, *hit = json.loads(line)
        hits[tuple(hit)].add(project)
    return hits


def write_csv(path, columns, rows):
    with path.open("w", encoding="utf-8-sig", newline="") as stream:
        writer = csv.writer(stream)
        writer.writerow(columns)
        writer.writerows(rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--semantic", action="store_true", help="Build both WPF shells and classify imports with Roslyn")
    parser.add_argument("--dotnet", help="Path to the .NET 10 executable")
    parser.add_argument("--output", type=Path, help="Directory for the JSON and CSV reports")
    parser.add_argument("--configuration", default="Release", choices=["Debug", "Release", "Snapshot"])
    args = parser.parse_args()
    destination = (args.output or (OUTPUT.with_name("boundaries-semantic") if args.semantic else OUTPUT)).resolve()
    if not args.semantic and (destination / "imports.csv").exists():
        parser.error("A semantic report already exists here. Use --semantic or choose another --output.")
    os.environ.update(DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1")
    dotnet, sdk = sdk_paths(args.dotnet)
    files, projects, links = inventory(dotnet, args.configuration)
    inputs = [{"Path": p, "Project": name, "Defines": projects[name]["defines"] if name in projects else []}
              for p in sorted(files) for name in sorted(links[p] or ["unassigned"])]
    destination.mkdir(exist_ok=True, parents=True)
    hashes = {p: sha256((ROOT / p).read_bytes()).hexdigest() for p in files}
    hits = inspect(dotnet, sdk, inputs, destination)
    if args.semantic:
        rows, imports = semantic_imports(dotnet, sdk, args.configuration, projects, hits, destination)
    if any(sha256((ROOT / p).read_bytes()).hexdigest() != h for p, h in hashes.items()):
        raise SystemExit("Source changed during inspection. Rerun for a consistent inventory.")
    counts = {s: Counter(files=0, shared=0) for s in SCOPES}
    for path, _, _, kind, *_ in hits:
        counts[scope(path)][kind] += 1
    for path in files:
        counts[scope(path)]["files"] += 1
        if len(links[path]) > 1:
            counts[scope(path)]["shared"] += 1
    write_csv(destination / "sources.csv", ["scope", "path", "git", "sha256", "project", "link"],
              ((scope(i["Path"]), i["Path"], files[i["Path"]], hashes[i["Path"]], i["Project"],
                links[i["Path"]].get(i["Project"], "")) for i in inputs))
    write_csv(destination / "symbols.csv", ["path", "line", "column", "kind", "symbol", "type", "member", "detail", "projects"],
              ((*hit, "|".join(sorted(names))) for hit, names in sorted(hits.items())))
    summary = {"head": run("git", "rev-parse", "HEAD").strip(), "configuration": args.configuration,
               "sdk": sdk.name, "projects": projects, "files": len(files), "git": Counter(files.values()),
               "shared": sum(len(names) > 1 for names in links.values()),
               "unassigned": sum(not names for names in links.values()),
               "symbols": len(hits), "kinds": Counter(hit[3] for hit in hits),
               "pinvoke": Counter(hit[4] for hit in hits if hit[3] == "pinvoke"), "scopes": counts}
    if args.semantic:
        write_csv(destination / "imports.csv",
                  ["project", "path", "line", "column", "target", "detail", "usage", "diagnostics"], rows)
        summary["imports"] = imports
        print("Compiler import classification:", imports["usage"])
    (destination / "summary.json").write_text(json.dumps(summary, indent=2, sort_keys=True) + "\n", encoding="utf-8")
    print(f"{len(files)} files, {summary['shared']} shared, {summary['unassigned']} unassigned, "
          f"{len(hits)} symbol locations. See {destination}")


if __name__ == "__main__":
    main()
