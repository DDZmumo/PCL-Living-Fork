// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using Tomlyn;
using Tomlyn.Model;
namespace PCLCS;
// Full LF declarations at 50b028da5fcad2226d74d901a41d8c43a249bfb2 (MPL-2.0 for PCLLF-original code).
// PCL/CE fixed-source provenance remains in Contracts; no CE policy imported.
public sealed partial class ModDependencyInspection<TContext,TMod,TDependency,TEdge,TIssue,TImpact,TReport,TOnlineProject,TOnlineDependency,TOnlineFile> {

        // NeoForge 1.20.4 also uses mods.toml; distinguish it using actual platform dependencies.
        private static string DeclaredFmlPlatform(List<TomlSection> sections, string metadataName, TContext context)
        {
            var platforms = sections.Where(section => section.Name.StartsWith("dependencies.", StringComparison.Ordinal))
                .Select(section => (Section: section, Id: FmlString(section, "modId")))
                .Where(entry => entry.Id is ("forge" or "neoforge") &&
                    ReadFmlDependencyKind(entry.Section, GetFmlDialect(context, entry.Id == "neoforge")) == ModDependencyKind.Required)
                .Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
            if (metadataName.Contains("neoforge") || platforms.Contains("neoforge"))
                return "neoforge";
            return platforms.Contains("forge") ? "forge" : "";
        }

        private static List<TomlSection> ReadForgeToml(string content)
        {
            TomlTable root;
            try {
                // The untyped model alone can accept duplicate assignments. Reject those before
                // a later value can overwrite the dependency ID or change its required status.
                Tomlyn.Parsing.SyntaxParser.ParseStrict(content, FmlTomlOptions, validate: true);
                root = TomlSerializer.Deserialize<TomlTable>(content, FmlTomlOptions);
            } catch (TomlException ex) {
                throw new FormatException("FML 元数据的 TOML 语法无效或嵌套过深。", ex);
            }
            if (root is null) throw new FormatException("FML 元数据为空。");
            var sections = new List<TomlSection> { new("", root) };
            bool incomplete = false;

            void AddTables(string name, object value)
            {
                if (value is not (TomlArray or TomlTableArray)) { incomplete = true; return; }
                foreach (object entry in (System.Collections.IEnumerable)value) {
                    if (entry is TomlTable table) sections.Add(new(name, table));
                    else incomplete = true;
                }
            }

            if (root.TryGetValue("mods", out var mods)) AddTables("mods", mods);
            if (root.TryGetValue("properties", out var properties)) {
                if (properties is TomlTable table) sections.Add(new("properties", table));
                else incomplete = true;
            }
            if (root.TryGetValue("dependencies", out var dependencies)) {
                if (dependencies is TomlTable owners) {
                    foreach (var pair in owners) AddTables("dependencies." + pair.Key, pair.Value);
                } else incomplete = true;
            }
            if (root.TryGetValue("features", out var features)) {
                if (features is TomlTable owners) {
                    foreach (var pair in owners) {
                        if (pair.Value is TomlTable table) sections.Add(new("features." + pair.Key, table));
                        else incomplete = true;
                    }
                } else incomplete = true;
            }
            if (incomplete) sections.Add(new("?", new TomlTable()));
            return sections;
        }

        private static string Scalar(TomlSection section, string key, string fallback = "") =>
            section.Values.TryGetValue(key, out var value) && value is string text ? text : fallback;

        private static void ReadForge(List<TomlSection> Sections, global::System.IO.Compression.ZipArchive Archive, global::System.String RootPath, global::System.String MetadataPath, global::System.Boolean Enabled, global::System.Boolean Nested, global::System.Boolean Neo, global::System.Collections.Generic.List<TMod> Items, TReport Report)
        {
            var GlobalSection = Sections[0];
            var FileProperties = Sections.FirstOrDefault(Entry => Entry.Name == "properties");
            if (Enabled && Sections.Any(section => section.Name == "?"))
                Incomplete(Report, Path.GetFileName(RootPath) + "：TOML 声明的表或数组类型无效，部分声明未解析。");
            var context = Report.Context;
            bool neoRuntime = context.LoaderKnown ? context.LoaderVersions.ContainsKey("neoforge") : Neo;
            bool usesNeoForgeVersionKey = neoRuntime && context.MinecraftVersion != "1.20.1";
            var dialect = GetFmlDialect(context, neoRuntime);
            string manifestVersion = ReadManifestHeaders(Archive).GetValueOrDefault("Implementation-Version", FmlNoManifestVersion);
            bool defaultLanguage = neoRuntime && AllowsDefaultFmlLanguage(context);
            string language = FmlString(GlobalSection, "modLoader",
                defaultLanguage && !GlobalSection.Values.ContainsKey("loaderVersion") ? "javafml" : null);
            string languageRange = FmlString(GlobalSection, "loaderVersion", defaultLanguage ? "*" : null);
            if (Enabled && (string.IsNullOrWhiteSpace(language) || languageRange is null))
                Incomplete(Report, Path.GetFileName(RootPath) + "：缺少有效的 modLoader 或 loaderVersion 声明。");
            foreach (var Section in Sections.Where(Entry => Entry.Name == "mods"))
            {
                string versionText = FmlString(Section, "version", "1") ?? "";
                string Version = Regex.Replace(versionText, @"\$\{(file|global)\.([A-Za-z0-9_.-]+)\}", match => {
                    string key = match.Groups[2].Value;
                    if (match.Groups[1].Value == "file") {
                        if (key == "jarVersion") return manifestVersion;
                        return FileProperties is null ? match.Value : Scalar(FileProperties, key, match.Value);
                    }
                    string value = key switch {
                        "mcVersion" => context.MinecraftVersion,
                        "neoForgeVersion" when usesNeoForgeVersionKey => context.LoaderVersions.GetValueOrDefault("neoforge"),
                        "forgeVersion" when !usesNeoForgeVersionKey => context.LoaderVersions.GetValueOrDefault(neoRuntime ? "neoforge" : "forge"),
                        _ => null
                    };
                    return string.IsNullOrWhiteSpace(value) ? match.Value : value;
                });
                if (Enabled && (Version.Length == 0 || !char.IsAsciiDigit(Version[0]) || Version.Contains("${", StringComparison.Ordinal)))
                    Incomplete(Report, Path.GetFileName(RootPath) + "：无法确认模组 " + Scalar(Section, "modId") + " 的 FML 版本声明。");
                var Item = NewMod(new global::Newtonsoft.Json.Linq.JValue(Scalar(Section, "modId")), new global::Newtonsoft.Json.Linq.JValue(Scalar(Section, "displayName")), new global::Newtonsoft.Json.Linq.JValue(Version), RootPath, MetadataPath, (Neo) ? ("NeoForge") : ("Forge"), Enabled, Nested);
                Item.IconPath = ReadIconPath(new global::Newtonsoft.Json.Linq.JValue(Scalar(Section, "logoFile", Scalar(GlobalSection, "logoFile"))));
                if (Section.Values.TryGetValue("provides", out var provided) && provided is TomlArray aliases)
                    Item.ConnectorProvides = aliases.OfType<string>().Where(alias => alias.Length is > 0 and <= 256).Distinct().ToArray();
                if (!neoRuntime && GlobalSection.Values.TryGetValue("clientSideOnly", out var clientOnly) && clientOnly is true)
                    Item.Side = "client";
                Items.Add(Item);
            }
            foreach (var Section in Sections.Where(Entry => Entry.Name.StartsWith("dependencies.", global::System.StringComparison.Ordinal)))
            {
                global::System.String OwnerId = Section.Name.Substring("dependencies.".Length);
                var Item = Items.FirstOrDefault(Entry => ((Entry.Id ?? "") == (OwnerId ?? "")));
                if (Item is null)
                {
                    if (Enabled)
                        Incomplete(Report, (global::System.IO.Path.GetFileName(RootPath) + "：依赖声明所属 ID 不存在：") + OwnerId);
                    continue;
                }
                ModDependencyKind? declaredKind = ReadFmlDependencyKind(Section, dialect);
                string Id = FmlString(Section, "modId") ?? "";
                string range = FmlString(Section, "versionRange", "*");
                string side = FmlString(Section, "side", "BOTH");
                string ordering = FmlString(Section, "ordering", "NONE");
                bool invalid = declaredKind is null || string.IsNullOrEmpty(Id) || range is null ||
                    side is not ("CLIENT" or "SERVER" or "BOTH") || ordering is not ("BEFORE" or "AFTER" or "NONE");
                if (Enabled && invalid)
                    Incomplete(Report, Path.GetFileName(RootPath) + "：无法读取 " + OwnerId + " 对 " + Id + " 的 FML 依赖声明。");
                Item.Dependencies.Add(new TDependency()
                {
                    Id = CanonicalId(Id),
                    Versions = new global::Newtonsoft.Json.Linq.JValue(range),
                    Syntax = "maven",
                    KindValue = declaredKind ?? ModDependencyKind.Required,
                    Side = side is "CLIENT" or "SERVER" ? side.ToLowerInvariant() : "*",
                    Ordering = !invalid && ordering is ("BEFORE" or "AFTER") ? ordering : null,
                    Reason = Scalar(Section, "reason"),
                    EnforceWhenPresent = declaredKind == ModDependencyKind.Optional,
                    IsUnknown = invalid
                });
            }
            foreach (var Item in Items)
            {
                var Features = Sections.FirstOrDefault(Entry => ((Entry.Name ?? "") == (("features." + Item.Id) ?? "")));
                string javaFeature = neoRuntime ? "javaVersion" : "java_version";
                if (Features is not null && Features.Values.ContainsKey(javaFeature))
                {
                    var range = FmlString(Features, javaFeature);
                    if (Enabled && range is null)
                        Incomplete(Report, Path.GetFileName(RootPath) + "：无法读取 " + Item.Id + " 的 Java 版本要求。");
                    Item.Dependencies.Add(new TDependency { Id = "java", Versions = new JValue(range), Syntax = "maven",
                        KindValue = ModDependencyKind.Required, IsUnknown = range is null });
                }
                // Forge FML uses the Forge major version; NeoForge's language loader version is a separate numbering scheme.
                if (language is ("javafml" or "lowcodefml") && languageRange is not null)
                {
                    Item.Dependencies.Add(new TDependency() { Id = language, Versions = new global::Newtonsoft.Json.Linq.JValue(languageRange), Syntax = "maven", KindValue = ModDependencyKind.Required, Reason = "FML 语言加载器版本" });
                }
            }
        }

        private static string FmlString(TomlSection section, string key, string absent = null) =>
            section.Values.TryGetValue(key, out var value) ? value as string : absent;

        private static bool AllowsDefaultFmlLanguage(TContext context)
        {
            // FML 7.0.3 made both fields optional. Older NeoForge and Forge still require them.
            if (context.AdditionalBuiltins.TryGetValue("javafml", out var fml) &&
                System.Version.TryParse(fml?.Split('-')[0], out var version))
                return version >= new System.Version(7, 0, 3);
            return System.Version.TryParse(context.MinecraftVersion, out var game) && game >= new System.Version(1, 21, 6);
        }

        private const string FmlNoManifestVersion = "0.0NONE";

        private enum FmlDependencyDialect { Mandatory, TypeWithMandatoryFallback, Type }

        private static FmlDependencyDialect GetFmlDialect(TContext context, bool neoRuntime)
        {
            if (!neoRuntime) return FmlDependencyDialect.Mandatory;
            if (!System.Version.TryParse(context.MinecraftVersion, out var gameVersion)) return FmlDependencyDialect.Type;
            // NeoForge 20.2/20.3 ship FML 1.0.16; the 20.4/20.5 generation accepts
            // type with a fallback to mandatory. The 20.6 generation drops the fallback.
            if (gameVersion < new System.Version(1, 20, 4)) return FmlDependencyDialect.Mandatory;
            return gameVersion < new System.Version(1, 20, 6)
                ? FmlDependencyDialect.TypeWithMandatoryFallback : FmlDependencyDialect.Type;
        }

        private static ModDependencyKind? ReadFmlDependencyKind(TomlSection section, FmlDependencyDialect dialect)
        {
            if (dialect == FmlDependencyDialect.Mandatory ||
                (dialect == FmlDependencyDialect.TypeWithMandatoryFallback &&
                 !section.Values.ContainsKey("type") && section.Values.ContainsKey("mandatory")))
                return section.Values.TryGetValue("mandatory", out var mandatory) ? mandatory switch {
                    true => ModDependencyKind.Required,
                    false => ModDependencyKind.Optional,
                    _ => null
                } : null;
            return FmlString(section, "type", "required")?.ToLowerInvariant() switch {
                "required" => ModDependencyKind.Required,
                "optional" => ModDependencyKind.Optional,
                "incompatible" => ModDependencyKind.Incompatible,
                "discouraged" => ModDependencyKind.Conflict,
                _ => null
            };
        }

        private static IEnumerable<string> ReadJarJarPaths(ZipArchive archive, TMod owner) {
            var metadata = archive.GetEntry("META-INF/jarjar/metadata.json");
            if (metadata is null) return [];
            var paths = new List<string>();
            foreach (var value in ArrayValues(JObject.Parse(ReadText(metadata))["jars"]).OfType<JObject>()) {
                string path = Text(value["path"]);
                if (string.IsNullOrEmpty(path)) continue;
                paths.Add(path);
                string group = Text(value["identifier"]?["group"]);
                string artifact = Text(value["identifier"]?["artifact"]);
                string range = Text(value["version"]?["range"]);
                string version = Text(value["version"]?["artifactVersion"]);
                if (owner is null || string.IsNullOrWhiteSpace(group) || string.IsNullOrWhiteSpace(artifact) ||
                    string.IsNullOrWhiteSpace(range) || string.IsNullOrWhiteSpace(version)) continue;
                (owner.JarJarDeclarations ??= []).Add(new(group, artifact, range, version, path,
                    value["isObfuscated"]?.Type == JTokenType.Boolean && value["isObfuscated"]!.Value<bool>(),
                    archive.GetEntry(path) is not null));
            }
            return paths;
        }

        private static bool IsModernFmlLibrary(ZipArchive archive, bool fromJarJar) {
            // FML reads modern mod IDs from metadata. JarJar can also load ordinary
            // Java libraries, and explicitly typed library bundles can contain mods.
            var headers = ReadManifestHeaders(archive);
            if (headers.ContainsKey("FMLCorePlugin") || headers.ContainsKey("TweakClass") || headers.ContainsKey("ContainedDeps"))
                return false;
            return headers.TryGetValue("FMLModType", out string type)
                ? type is "LIBRARY" or "GAMELIBRARY" or "LANGPROVIDER"
                : fromJarJar;
        }

        private const string ModLauncherServicePath = "META-INF/services/cpw.mods.modlauncher.api.ITransformationService";

        private static bool IsModLauncherJar(string path) => path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jar.old", StringComparison.OrdinalIgnoreCase);

        private static bool SupportsModLauncherService(TContext context) {
            if (context.LoaderVersions.ContainsKey("forge") && !IsLegacyForge(context)) return true;
            if (!context.LoaderVersions.TryGetValue("neoforge", out string loader)) return false;
            // NeoForge 21.9 switched to a different early service discovery mechanism.
            return Version.TryParse(context.MinecraftVersion, out var minecraft)
                ? minecraft < new Version(1, 21, 9)
                : Version.TryParse(loader?.Split('-')[0], out var neo) && neo.Major is 20 or 21 && neo < new Version(21, 9);
        }

        private static bool HasModLauncherService(ZipArchive archive) {
            var entry = archive.GetEntry(ModLauncherServicePath);
            if (entry is null || entry.Length > 16 * 1024) return false;
            // A named module declares services in its module descriptor, ahead of a classpath service file.
            if (archive.GetEntry("module-info.class") is not null ||
                ReadManifestHeaders(archive).TryGetValue("Multi-Release", out string multiRelease) &&
                multiRelease.Equals("true", StringComparison.OrdinalIgnoreCase) && archive.Entries.Any(candidate =>
                    candidate.FullName.StartsWith("META-INF/versions/", StringComparison.Ordinal) &&
                    candidate.FullName.EndsWith("/module-info.class", StringComparison.Ordinal))) return false;
            using var lines = new StringReader(ReadText(entry));
            for (int count = 0; count < 128 && lines.ReadLine() is { } line; count++) {
                int comment = line.IndexOf('#');
                string provider = (comment < 0 ? line : line[..comment]).Trim();
                if (HasEntrypointClass(archive, provider)) return true;
            }
            return false;
        }
}
