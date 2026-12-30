// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable disable
using System;
using System.Linq;
using Newtonsoft.Json.Linq;
namespace PCLCS;
// Full LF declarations at 50b028da5fcad2226d74d901a41d8c43a249bfb2 (MPL-2.0 for PCLLF-original code).
// PCL/CE fixed-source provenance remains in Contracts; no CE policy imported.
public sealed partial class ModDependencyInspection<TContext,TMod,TDependency,TEdge,TIssue,TImpact,TReport,TOnlineProject,TOnlineDependency,TOnlineFile> {

        private static bool ReadLegacyArchive(global::System.IO.Compression.ZipArchive Archive, global::System.String RootPath, global::System.String NestedPath, global::System.Boolean Enabled, global::System.Boolean Nested, global::System.Int32 Depth, TReport Report, ReadBudget Budget, global::System.Threading.CancellationToken Token)
        {
            // Forge 1.12 discovers class-level @Mod annotations, not modern TOML or every mcmod.info entry.
            // Rules: https://github.com/MinecraftForge/MinecraftForge/blob/1.12.x/src/main/java/net/minecraftforge/fml/common/FMLModContainer.java
            // Embedded dependencies: https://docs.minecraftforge.net/en/1.12.x/gettingstarted/dependencymanagement/
            global::System.String CacheKey = (global::System.String)null;
            global::System.Int32 BeforeMods = Report.Mods.Count;
            global::System.Int32 BeforeNotices = Report.Notices.Count;
            if (!Nested && !Budget.NoCache)
            {
                var SourceInfo = new global::System.IO.FileInfo(RootPath);
                CacheKey = ((((((((((((FilePathKey(RootPath) + "|") + SourceInfo.Length) + "|") + SourceInfo.LastWriteTimeUtc.Ticks) + "|") + SourceInfo.CreationTimeUtc.Ticks) + "|") + Enabled) + "|") + Report.Context.MinecraftVersion) + "|") + global::System.String.Join(";", Report.Context.LoaderVersions.OrderBy(Pair => Pair.Key).Select(Pair => ((Pair.Key + "=") + Pair.Value))));
                LegacyCacheEntry Saved = (LegacyCacheEntry)null;
                if (((!(Budget.ForceFresh)) && (LegacyCache.TryGetValue(CacheKey, out Saved))))
                {
                    Report.Mods.AddRange(Saved.Mods.Select(Item => Item.CopyWithEnabled(Enabled)));
                    foreach (var Notice in Saved.Notices)
                        Incomplete(Report, Notice);
                    return Saved.LaunchWrapper;
                }
            }
            var Descriptions = new global::System.Collections.Generic.List<global::Newtonsoft.Json.Linq.JObject>();
            var Info = Archive.GetEntry("mcmod.info");
            if (Info is not null)
            {
                try
                {
                    var Json = global::Newtonsoft.Json.Linq.JToken.Parse(ReadText(Info));
                    Descriptions.AddRange(ArrayValues((Json is JArray) ? (Json) : (Json["modList"])).OfType<JObject>());
                }
                catch (global::System.Exception ex) when (((ex is global::Newtonsoft.Json.JsonException) || (ex is global::System.IO.InvalidDataException)))
                {
                    if (Enabled)
                        Incomplete(Report, global::System.IO.Path.GetFileName(RootPath) + "：无法完整读取 mcmod.info，继续检查 @Mod 声明。");
                }
            }
            var Items = new global::System.Collections.Generic.List<TMod>();
            var Total = default(global::System.Int64);
            var Count = default(global::System.Int32);
            var Headers = ReadManifestHeaders(Archive);
            global::System.String PluginName = (global::System.String)null;
            if (Headers.TryGetValue("FMLCorePlugin", out PluginName))
            {
                try
                {
                    var Plugin = Archive.GetEntry(PluginName.Replace('.', '/') + ".class");
                    global::Newtonsoft.Json.Linq.JObject Core = (global::Newtonsoft.Json.Linq.JObject)null;
                    if ((Plugin is not null && ((Plugin.Length) <= (global::System.Int64)(MaxMetadataBytes))))
                    {
                        using (var Stream = Plugin.Open())
                        using (var ClassReader = new LegacyClassReader(Stream, Plugin.Length))
                        {
                            Core = ClassReader.ReadMod(1);
                        }
                    }
                    var PluginCore = Core;
                    global::System.String ContainerName = Text(Core?["container"]);
                    if (!string.IsNullOrEmpty(ContainerName))
                    {
                        var Container = Archive.GetEntry(ContainerName.Replace('.', '/') + ".class");
                        if ((Container is not null && ((Container.Length) <= (global::System.Int64)(MaxMetadataBytes))))
                        {
                            using (var Stream = Container.Open())
                            using (var ClassReader = new LegacyClassReader(Stream, Container.Length))
                            {
                                Core = ClassReader.ReadMod(2);
                            }
                            if (!string.IsNullOrEmpty(Text(Core?["modId"])))
                            {
                                var Item = NewMod(Core["modId"], Core["name"], Core["version"], RootPath, NestedPath + Container.FullName, "Forge (旧版核心插件)", Enabled, Nested);
                                Item.IsRuntimeCandidate = (Text(PluginCore?["uncertain"]) == "True");
                                Items.Add(Item);
                                if (((Item.IsRuntimeCandidate) && (Enabled)))
                                    Incomplete(Report, ((global::System.IO.Path.GetFileName(RootPath) + "：核心插件按运行环境决定是否注册 ") + Item.Id) + "，未将其作为可自动安装的缺失依赖。");
                            }
                        }
                    }
                }
                catch (global::System.Exception ex) when (((ex is global::System.IO.IOException) || (ex is global::System.FormatException)))
                {
                    if (Enabled)
                        Incomplete(Report, global::System.IO.Path.GetFileName(RootPath) + "：核心插件的运行时模组信息无法静态确认。");
                }
            }
            // Exact Forge ITypeDiscoverer.classFile rule: do not discover Scala Foo$.class, whitespace copies or __MACOSX files.
            foreach (var Entry in Archive.Entries.Where(Value => ((!(Value.FullName.StartsWith("__MACOSX", global::System.StringComparison.Ordinal))) && (global::System.Text.RegularExpressions.Regex.IsMatch(Value.FullName, @"\A[^\s\$]+(\$[^\s]+)?\.class\z")))))
            {
                Token.ThrowIfCancellationRequested();
                Count += 1;
                if (((((Count) > (50000)) || ((Entry.Length) > (((4L) * 1024L) * 1024L))) || ((Entry.Length) > ((((128L) * 1024L) * 1024L) - (Total)))))
                {
                    if (Enabled)
                        Incomplete(Report, global::System.IO.Path.GetFileName(RootPath) + "：旧版类声明扫描达到读取上限。");
                    break;
                }
                Total += Entry.Length;
                try
                {
                    global::Newtonsoft.Json.Linq.JObject Annotation;
                    using (var Stream = Entry.Open())
                    using (var ClassReader = new LegacyClassReader(Stream, Entry.Length))
                    {
                        Annotation = ClassReader.ReadMod();
                    }
                    if (Annotation is null)
                        continue;
                    global::System.String Id = Text(Annotation["modid"]);
                    var Description = Descriptions.FirstOrDefault(Value => ((Text(Value["modid"]) ?? "") == (Id ?? "")));
                    global::System.Boolean MetadataOverrides = (Annotation["useMetadata"] is null || (Text(Annotation["useMetadata"]).Equals("true", global::System.StringComparison.OrdinalIgnoreCase)));
                    global::System.String Name = Text(Annotation["name"]);
                    global::System.String Version = Text(Annotation["version"]);
                    if ((Description is not null && ((((MetadataOverrides) || string.IsNullOrEmpty(Name))))))
                        Name = Text(Description["name"]);
                    if (string.IsNullOrEmpty(Version))
                    {
                        var Properties = Archive.GetEntry("version.properties");
                        if (Properties is not null)
                        {
                            var Match = global::System.Text.RegularExpressions.Regex.Match(ReadText(Properties), (@"(?m)^\s*" + global::System.Text.RegularExpressions.Regex.Escape(Id)) + @"\.version\s*[=:]\s*([^\r\n\\]+)\s*$");
                            if (Match.Success)
                                Version = Match.Groups[1].Value.Trim();
                        }
                        if ((string.IsNullOrEmpty(Version) && Description is not null))
                            Version = Text(Description["version"]);
                    }
                    if (Version.Contains("${"))
                        Version = "";
                    var Item = NewMod(new global::Newtonsoft.Json.Linq.JValue(Id), new global::Newtonsoft.Json.Linq.JValue(Name), new global::Newtonsoft.Json.Linq.JValue(Version), RootPath, NestedPath + Entry.FullName, "Forge (旧版)", Enabled, Nested);
                    if (Description is not null)
                        Item.IconPath = ReadIconPath(Description["logoFile"]);
                    if (Text(Annotation["clientSideOnly"]).Equals("true", global::System.StringComparison.OrdinalIgnoreCase))
                        Item.Side = "client";
                    if (Text(Annotation["serverSideOnly"]).Equals("true", global::System.StringComparison.OrdinalIgnoreCase))
                        Item.Side = "server";
                    if (((Description is not null && (MetadataOverrides)) && (Text(Description["useDependencyInformation"]).Equals("true", global::System.StringComparison.OrdinalIgnoreCase))))
                    {
                        foreach (var Required in ArrayValues(Description["requiredMods"]))
                            AddLegacyDependency(Item, Text(Required), ModDependencyKind.Required);
                        foreach (var OptionalValue in ArrayValues(Description["dependencies"]).Concat(ArrayValues(Description["dependants"])))
                            AddLegacyDependency(Item, Text(OptionalValue), ModDependencyKind.Optional);
                    }
                    else
                    {
                        foreach (var Raw in Text(Annotation["dependencies"]).Split(';').Where(Value => !(global::System.String.IsNullOrWhiteSpace(Value))))
                        {
                            global::System.String[] Parts = Raw.Split(':');
                            global::System.String[] Instructions = Parts[0].Trim().Split('-');
                            if ((((Parts.Length) != (2)) || (Instructions.Any(Value => !(new[] { "required", "before", "after", "client", "server" }.Contains(Value))))))
                            {
                                if (Enabled)
                                    Incomplete(Report, global::System.IO.Path.GetFileName(RootPath) + "：无法完整解析旧版依赖声明。");
                                continue;
                            }
                            global::System.String Side = (Instructions.Contains("client")) ? ("client") : (((Instructions.Contains("server")) ? ("server") : ("*")));
                            AddLegacyDependency(Item, Parts[1], (Instructions.Contains("required")) ? (ModDependencyKind.Required) : (ModDependencyKind.Optional), Side);
                        }
                    }
                    global::System.String MinecraftRange = Text(Annotation["acceptedMinecraftVersions"]);
                    if (new[] { "[1.12]", "[1.12.1]", "[1.12,1.12.1]" }.Contains(MinecraftRange))
                        MinecraftRange = "[1.12,1.12.2]";
                    if (!string.IsNullOrEmpty(MinecraftRange))
                        AddLegacyDependency(Item, "minecraft@" + MinecraftRange, ModDependencyKind.Required);
                    Items.Add(Item);
                }
                catch (global::System.Exception ex) when (((ex is global::System.IO.IOException) || (ex is global::System.FormatException)))
                {
                    if (Enabled)
                        Incomplete(Report, global::System.IO.Path.GetFileName(RootPath) + "：部分旧版类声明无法读取。");
                }
            }
            bool launchWrapper = false;
            if (((Items.Count) == (0)))
            {
                // Core plugins may construct containers at runtime. Keep descriptions for detail UI only, never as duplicate IDs.
                foreach (var Description in Descriptions)
                {
                    try
                    {
                        var Item = NewMod(Description["modid"], Description["name"], Description["version"], RootPath, NestedPath + "mcmod.info", "Forge (旧版)", Enabled, Nested);
                        Item.IsMetadataOnly = true;
                        Item.IconPath = ReadIconPath(Description["logoFile"]);
                        Items.Add(Item);
                    }
                    catch (global::System.FormatException )
                    {
                        // Unexpanded templates do not establish a loader ID.
                    }
                }
                launchWrapper = !Nested && IsLegacyForge(Report.Context) && Version.TryParse(Report.Context.MinecraftVersion, out var minecraft) &&
                    minecraft >= new Version(1, 6, 1) && Headers.TryGetValue("TweakClass", out string tweaker) &&
                    HasEntrypointClass(Archive, tweaker);
                if (launchWrapper)
                    Items.Add(StartupService(RootPath, "META-INF/MANIFEST.MF", "Forge (旧版)", Enabled));
                else if (Enabled)
                    Incomplete(Report, global::System.IO.Path.GetFileName(RootPath) + "：未找到静态 @Mod 声明，可能通过核心插件在运行时注册。");
            }
            Report.Mods.AddRange((global::System.Collections.Generic.IEnumerable<TMod>)Items);
            global::System.String Contained = (global::System.String)null;
            if (Headers.TryGetValue("ContainedDeps", out Contained))
            {
                var Paths = Contained.Split(new[] { ' ' }, global::System.StringSplitOptions.RemoveEmptyEntries).Select(Name => Archive.GetEntry("META-INF/libraries/" + Name) is not null ? ("META-INF/libraries/" + Name) : (Name));
                ReadNestedArchives(Archive, Paths, RootPath, NestedPath, Enabled, Depth, Report, Budget, Token);
            }
            if (CacheKey is not null)
            {
                if (((LegacyCache.Count) >= (1024)))
                    LegacyCache.Clear();
                LegacyCache[CacheKey] = new LegacyCacheEntry()
                {
                    Mods = Report.Mods.Skip(BeforeMods).Select(Item => Item.CopyWithEnabled(Enabled)).ToList(),
                    Notices = Report.Notices.Skip(BeforeNotices).ToList(),
                    LaunchWrapper = launchWrapper
                };
            }
            return launchWrapper;
        }

        private static void AddLegacyDependency(TMod Item, global::System.String Raw, ModDependencyKind Kind, global::System.String Side = "*")
        {
            Raw = Raw.Trim();
            global::System.Int32 At = Raw.IndexOf('@');
            global::System.String Id = (((At) < (0)) ? (Raw) : (Raw.Substring(0, At))).Trim();
            if ((Id == "*"))
                return; // A load-order rule, not a dependency on a mod called *.
            Item.Dependencies.Add(new TDependency()
            {
                Id = Id,
                Versions = new global::Newtonsoft.Json.Linq.JValue(((At) < (0)) ? ("*") : (Raw.Substring((At) + (1)).Trim())),
                KindValue = Kind,
                Syntax = "maven",
                Side = Side,
                EnforceWhenPresent = (Kind == ModDependencyKind.Optional),
                IsUnknown = !(global::System.Text.RegularExpressions.Regex.IsMatch(Id, "^[A-Za-z0-9_.-]+$"))
            });
        }
}
