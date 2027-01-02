#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Offline checks for shell snapshot selection and positive/negative isolation evidence."""
import io
from pathlib import Path
import runpy
import tarfile
import tempfile
import unittest

matrix = runpy.run_path(str(Path(__file__).resolve().parents[1] / "Test-ShellMatrix.py"))
HOST, SHARED = matrix["HOST"], matrix["SHARED"]
MODERN, CLASSIC = matrix["MODERN"], matrix["CLASSIC"]
PROJECTS = matrix["PROJECTS"]


def make_archive(path, names):
    with tarfile.open(path, "w") as archive:
        for name in names:
            info = tarfile.TarInfo(name)
            info.size = 1
            archive.addfile(info, io.BytesIO(b"x"))


class ShellMatrixTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()

    def test_snapshots_exclude_private_inputs_and_stale_files(self):
        common = {"src/Core/PCLLF.Core/PCLLF.Core.csproj", "src/WPF/Shared/ModernCore/Common.cs", "presentation/Common.cs",
                  PROJECTS[HOST], PROJECTS[SHARED]}
        modern = {PROJECTS[MODERN[0]], "src/WPF/Shared/ModernCore/PCLLF.WPF.Core.csproj", "src/WPF/Modern/Presentation/Theme.xaml"}
        classic = {PROJECTS[CLASSIC[0]], "src/WPF/Shared/ClassicCore/Glass.cs", "classic/presentation/Theme.xaml"}
        stale = {"src/WPF/Host/bin/LivingPCL.dll", "src/WPF/Host/obj/Main.g.cs", "artifacts/pkg/LivingPCL.dll"}
        make_archive(self.root / "source.tar", common | modern | classic | stale)
        make_archive(self.root / "shared.tar", ["Shared/Core.cs", "Shared/bin/stale.dll"])
        for flavor, selected in [("Both", modern | classic), ("ModernOnly", modern), ("ClassicOnly", classic)]:
            path = self.root / flavor
            matrix["extract"](self.root, path, flavor)
            files = {f.relative_to(path).as_posix() for f in path.rglob("*") if f.is_file()}
            self.assertEqual(files, selected | common | {"MeloongCore/Shared/Core.cs"})
        # A second snapshot must not reuse the first one's output.
        with self.assertRaises(FileExistsError):
            matrix["extract"](self.root, self.root / "Both", "Both")

    def test_archive_cannot_write_outside_copy(self):
        make_archive(self.root / "source.tar", ["../outside"])
        with self.assertRaisesRegex(ValueError, "archive member"):
            matrix["extract"](self.root, self.root / "Both", "Both")
        self.assertFalse((self.root / "outside").exists())

    def test_direct_and_transitive_references_in_both(self):
        graph = {HOST: [MODERN[0], CLASSIC[0]], MODERN[0]: [SHARED, *MODERN[1:]],
                 CLASSIC[0]: [SHARED, *CLASSIC[1:]], SHARED: []}
        errors = []
        matrix["audit_graph"](graph, "Both", "PE", errors)
        self.assertFalse(errors)
        graph[SHARED].append("Bridge")
        graph["Bridge"] = [CLASSIC[2].lower()]
        matrix["audit_graph"](graph, "Both", "PE", errors)
        for origin in [SHARED, "Bridge", MODERN[0]]:
            self.assertIn(f"PE: {origin} reaches forbidden {CLASSIC[2]}", errors)

    def test_real_path_and_import_origin_are_independent_of_link_name(self):
        items = [
            ("Compile", "src/WPF/Modern/Main/File.cs", "Neutral.cs", "", ""),
            ("Resource", "src/Shared/Desktop/Logo.png", "Logo.png", "", "src/WPF/Modern/Presentation/Hidden.targets"),
        ]
        projects = {CLASSIC[0]: {"project": PROJECTS[CLASSIC[0]], "items": items}}
        errors = []
        matrix["project_graph"](projects, "Both", errors)
        for path in ["src/WPF/Modern/Main/File.cs", "src/WPF/Modern/Presentation/Hidden.targets"]:
            self.assertTrue(any(path in error for error in errors))

    def test_deps_runtime_assets_and_unreachable_libraries(self):
        target = ".NETCoreApp,Version=v10.0/win-x64"
        libraries = {n + "/1.0": {"runtime": {n + ".dll": {}}} for n in [HOST, SHARED, *CLASSIC]}
        libraries[HOST + "/1.0"]["dependencies"] = {n: "1.0" for n in [SHARED, *CLASSIC]}
        deps = {"runtimeTarget": {"name": target}, "targets": {target: libraries}, "libraries": dict(libraries)}
        errors = []
        matrix["dependency_graph"](deps, "ClassicOnly", "win-x64", errors)
        self.assertFalse(errors)
        deps["libraries"][MODERN[2] + ".Reference/1.0"] = {}
        del libraries[CLASSIC[2] + "/1.0"]
        matrix["dependency_graph"](deps, "ClassicOnly", "win-x64", errors)
        self.assertTrue(any(MODERN[2] in error for error in errors))
        self.assertTrue(any(CLASSIC[2] in error for error in errors))

    def test_compiled_literals_and_implicit_pack_uris(self):
        keys = {HOST.lower(): {"images/logo.png"}, CLASSIC[0].lower(): {"applicationresources.baml"}}
        errors = []
        for value in ["pack://application:,,,/images/Logo.png", "/LivingPCL;component/Images/Logo.png",
                      "/PCLLF.Classic;component/ApplicationResources.xaml", "PCLLF.Presentation.Controls",
                      "pack://application:,,,/Plain Craft Launcher 2;component/Images/"]:
            matrix["check_literal"](value, CLASSIC[0], "test", "Both", keys, errors)
        self.assertFalse(errors)
        for value in ["pack://application:,,,/images/missing.png", "/PCLLF.Modern;v1.0.0.0;component/X.xaml",
                      "PCLLF.Modern.HiddenPage", "View, PCLLF.Modern, Version=1.0.0.0", "PCLLF.WPF.Core.dll", "assembly=PCLLF.Presentation"]:
            with self.subTest(value=value):
                errors = []
                matrix["check_literal"](value, CLASSIC[0], "test", "Both", keys, errors)
                self.assertTrue(errors)

    def test_only_final_markup_and_actual_manifest_keys_are_accepted(self):
        name = CLASSIC[0]
        original = "src/WPF/Classic/Main/Application.xaml"
        generated = "src/WPF/Classic/Main/obj/Application.xaml"
        (self.root / generated).parent.mkdir(parents=True)
        (self.root / original).write_text('<Page xmlns:v="clr-namespace:Controls;assembly=PCLLF.Presentation"/>')
        (self.root / generated).write_text('<Page xmlns:v="clr-namespace:Controls;assembly=PCLLF.Classic.Presentation"/>')
        items = [("OriginalClassicMarkup", original, "", "", ""), ("Page", generated, "App.xaml", "", "")]
        projects = {name: {"project": PROJECTS[name], "items": items}}
        keys = ["app.baml"]
        metadata = {name: {"Resources": {name + ".g.resources": keys},
                           "ShellLiterals": [], "Members": [], "TypeReferences": []}}
        errors = []
        matrix["audit_resources"](self.root, projects, metadata, "Both", errors)
        self.assertFalse(errors)
        (self.root / generated).write_text('<Page xmlns:v="clr-namespace:C;assembly=PCLLF.Presentation" Source="X.xaml"/>')
        keys[:] = ["stale.baml"]
        matrix["audit_resources"](self.root, projects, metadata, "Both", errors)
        for fragment in ["forbidden assembly", "app.baml", "stale.baml", "X.xaml"]:
            self.assertTrue(any(fragment in e for e in errors), errors)

    def test_renamed_binary_and_its_private_dependencies_are_rejected(self):
        names = [HOST, SHARED, *MODERN]
        files = [self.root / (name + ".dll") for name in names]
        for file in files:
            file.touch()
        entries = [{"Name": name, "References": names[1:] if name == HOST else []} for name in names]
        errors = []
        matrix["audit_binaries"](self.root, files, entries, "ModernOnly", errors)
        self.assertFalse(errors)
        files.append(self.root / "helper.dll")
        entries.append({"Name": CLASSIC[0], "References": [MODERN[1]]})
        matrix["audit_binaries"](self.root, files, entries, "ModernOnly", errors)
        self.assertTrue(any("helper.dll" in e for e in errors))
        self.assertTrue(any("reaches forbidden" in e for e in errors))

    def test_computed_assembly_load_requires_review(self):
        source = self.root / "Load.cs"
        source.write_text("class A { object Load(string name) => Assembly.Load(name); }")
        items = [("Compile", source.name, "", "", "")]
        projects = {SHARED: {"project": PROJECTS[SHARED], "items": items}}
        metadata = {SHARED: {"Resources": {}, "ShellLiterals": [], "TypeReferences": [],
                             "Members": ["System.Reflection.Assembly::Load"]}}
        errors = []
        matrix["audit_resources"](self.root, projects, metadata, "Both", errors)
        self.assertTrue(any("Load.cs:1" in e for e in errors))


if __name__ == "__main__":
    unittest.main()
