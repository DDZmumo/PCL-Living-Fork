// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable disable
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Microsoft.VisualBasic.CompilerServices;
using Tomlyn;
using Tomlyn.Model;
using static PCLCS.ModDependencyVersions;
namespace PCLCS;
// Full LF declarations at 50b028da5fcad2226d74d901a41d8c43a249bfb2 (MPL-2.0 for PCLLF-original code).
// PCL/CE fixed-source provenance remains in Contracts; no CE policy imported.
public sealed partial class ModDependencyInspection<TContext,TMod,TDependency,TEdge,TIssue,TImpact,TReport,TOnlineProject,TOnlineDependency,TOnlineFile> {

        private const global::System.Int32 MaxMetadataBytes = ((1024) * (1024));
        private const global::System.Int64 MaxNestedBytes = (((64L) * 1024L) * 1024L);
        private const global::System.Int32 MaxNestedDepth = 4;
        private const global::System.Int32 MaxNestedCount = 256;

        public static TReport Inspect(global::System.String modsFolder, TContext context = null, global::System.Threading.CancellationToken token = default(global::System.Threading.CancellationToken))
        {
            var Result = Index.Inspect(modsFolder, (context) ?? (new TContext()), token, false);
            RememberLoaderWarnings(modsFolder, Result);
            return Result;
        }
        public static TReport RebuildIndex(global::System.String ModsFolder, TContext Context = null, global::System.Threading.CancellationToken Token = default(global::System.Threading.CancellationToken))
        {
            var Result = Index.Inspect(ModsFolder, (Context) ?? (new TContext()), Token, true);
            RememberLoaderWarnings(ModsFolder, Result);
            return Result;
        }
        public static TReport InspectForImpact(string modsFolder, TContext context, CancellationToken token = default)
        {
            var result = Index.InspectForImpact(modsFolder, context ?? new TContext(), token);
            RememberLoaderWarnings(modsFolder, result);
            return result;
        }
        public static TReport InspectForUpdate(string modsFolder, TContext context, CancellationToken token) {
            var report = Index.InspectForUpdate(modsFolder, context, token);
            RememberLoaderWarnings(modsFolder, report);
            return report;
        }
        /// <summary>Read one archive with the shared loader parser, without folder scans, disk indexes or legacy caches.</summary>
        public static TReport ReadSingleArchive(string fileName, TContext context, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            var result = new TReport { Context = context ?? new TContext() };
            result.Builtins = CreateBuiltins(result.Context);
            try
            {
                if ((File.GetAttributes(fileName) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("跳过链接文件");
                using (var stream = new FileStream(fileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, false))
                    ReadArchive(archive, Path.GetFullPath(fileName), "", true, false, 0, result,
                        new ReadBudget { ForceFresh = true, NoCache = true }, token, rootFile: stream);
                BuildReport(result, token);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is UnauthorizedAccessException ||
                error is JsonException || error is FormatException || error is DecoderFallbackException ||
                error is ArgumentException || error is InvalidOperationException || error is OverflowException)
            {
                Incomplete(result, Path.GetFileName(fileName) + "：无法完整读取元数据（" + error.Message + "）。");
            }
            return result;
        }
        internal static TReport ReadArchiveBytes(byte[] bytes, TContext context, CancellationToken token) {
            using var stream = new MemoryStream(bytes, false);
            var result = ReadArchiveDeclarations(stream, Path.Combine(Path.GetTempPath(), "PCL-platform-metadata.jar"), context, token);
            BuildReport(result, token);
            return result;
        }

        /// <summary>Parse loader declarations from a seekable local or remote JAR for a combined dependency check.</summary>
        public static TReport ReadArchiveDeclarations(Stream stream, string target, TContext context, CancellationToken token = default) {
            token.ThrowIfCancellationRequested();
            var result = new TReport { Context = context };
            result.Builtins = CreateBuiltins(context);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, true);
            ReadArchive(archive, Path.GetFullPath(target), "", true, false, 0, result,
                new ReadBudget { ForceFresh = true, NoCache = true }, token, rootFile: stream);
            return result;
        }
        public static TReport ScanRaw(global::System.String ModsFolder, TContext Context, global::System.Threading.CancellationToken Token, global::System.Boolean ForceFresh = false)
            => ScanRawCore(ModsFolder, Context, Token, ForceFresh, null);

        public static TReport InspectReplacementSet(string modsFolder, TContext context,
            IReadOnlyDictionary<string, string> enabledReplacements, CancellationToken token, out List<string> unverified)
            => InspectReplacementSet(modsFolder, context, enabledReplacements, token, out unverified, out _);

        public static TReport InspectReplacementSet(string modsFolder, TContext context,
            IReadOnlyDictionary<string, string> enabledReplacements, CancellationToken token, out List<string> unverified, out TReport before)
        {
            context ??= new TContext();
            var pending = enabledReplacements.ToDictionary(pair => FilePathKey(pair.Key), pair => pair.Value,
                StringComparer.OrdinalIgnoreCase);
            var unreadable = new List<string>();
            var report = Index.ProjectUpdate(modsFolder, context, token, out before, path =>
            {
                if (!pending.Remove(FilePathKey(path), out string staged))
                    return null;
                var candidate = ReadSingleArchive(staged, context, token);
                if (candidate.MetadataIncomplete)
                    unreadable.Add("无法完整核对新版模组 " + Path.GetFileName(staged) + " 的元数据。");
                return candidate;
            });
            foreach (string original in pending.Keys)
                unreadable.Add("未能在当前加载器的模组目录中核对原文件：" + Path.GetFileName(original));
            unverified = unreadable;
            return report;
        }

        private static string LegacyModFolder(TContext context)
        {
            string name = context.LegacyForgeVersionFolder;
            if (name is null || !IsLegacyForge(context)) return null;
            // Explicit legacy contexts can identify Forge by its loader version
            // alone. When Minecraft itself is known to be legacy, require a match.
            return ModFileDiscovery.IsLegacyVersion(context.MinecraftVersion) && name != context.MinecraftVersion ? null : name;
        }

        private static TReport ScanRawCore(string ModsFolder, TContext Context, CancellationToken Token, bool ForceFresh,
            Func<string, TReport> ReadMetadata)
        {
            Token.ThrowIfCancellationRequested();
            var Result = new TReport() { Context = (Context) ?? (new TContext()) };
            Result.Builtins = CreateBuiltins(Result.Context);
            void ReadFailed(Exception error)
            {
                Result.IndexReadFailed = true;
                Incomplete(Result, "无法枚举模组目录：" + error.Message);
            }
            foreach (var folder in ModFileDiscovery.Enumerate(ModsFolder, LegacyModFolder(Result.Context),
                Token.ThrowIfCancellationRequested, ReadFailed))
            {
                Token.ThrowIfCancellationRequested();
                if (folder.IsLink)
                {
                    Incomplete(Result, "跳过链接目录：" + Path.GetFileName(folder.Path));
                    continue;
                }
                foreach (var name in folder.LinkedFiles)
                {
                    Token.ThrowIfCancellationRequested();
                    Result.IndexReadFailed = true;
                    if (ArchiveEnabled(name)) Incomplete(Result, name + "：无法完整读取元数据（跳过链接文件）。");
                    else Result.Notices.Add(name + "：已禁用，无法读取元数据。");
                }
                foreach (var file in folder.Files)
                {
                    Token.ThrowIfCancellationRequested();
                    string FullPath = file.FullName;
                    var Metadata = ReadMetadata is null ? ReadFileMetadata(FullPath, Result.Context, Token, ForceFresh) : ReadMetadata(FullPath);
                    Result.Mods.AddRange(Metadata.Mods);
                    Result.Notices.AddRange(Metadata.Notices);
                    Result.MetadataIncomplete |= Metadata.MetadataIncomplete;
                    Result.IndexReadFailed |= Metadata.IndexReadFailed;
                }
            }
            CaptureHpsMarkers(Result, Token);
            BuildReport(Result, Token);
            return Result;
        }

        private static bool ArchiveEnabled(string Path) => !Path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) && !Path.EndsWith(".old", StringComparison.OrdinalIgnoreCase);

        // Keep per-file parse diagnostics separate from graph evaluation so a changed inventory
        // can reuse the declarations of unchanged files without carrying stale graph warnings.
        private static TReport ReadFileMetadata(string FullPath, TContext Context, CancellationToken Token, bool ForceFresh)
        {
            var Result = new TReport { Context = Context };
            bool Enabled = ArchiveEnabled(FullPath);
            try
            {
                if (((global::System.Int32)(((global::System.IO.File.GetAttributes(FullPath) & global::System.IO.FileAttributes.ReparsePoint))) != (0)))
                    throw new global::System.IO.IOException("跳过链接文件");
                using (var Stream = new global::System.IO.FileStream(FullPath, global::System.IO.FileMode.Open, global::System.IO.FileAccess.Read, global::System.IO.FileShare.ReadWrite | global::System.IO.FileShare.Delete))
                using (var Archive = new global::System.IO.Compression.ZipArchive(Stream, global::System.IO.Compression.ZipArchiveMode.Read, false))
                {
                    var Budget = new ReadBudget() { ForceFresh = ForceFresh };
                    ReadArchive(Archive, global::System.IO.Path.GetFullPath(FullPath), "", Enabled, false, 0, Result, Budget, Token, rootFile: Stream);
                }
            }
            catch (global::System.OperationCanceledException )
            {
                throw;
            }
            catch (global::System.Exception ex) when (((((((ex is global::System.IO.IOException) || (ex is global::System.IO.InvalidDataException)) || (ex is global::System.UnauthorizedAccessException)) || (ex is global::Newtonsoft.Json.JsonException)) || (ex is global::System.FormatException)) || (ex is global::System.Text.DecoderFallbackException)))
            {
                if ((((((ex is global::System.IO.IOException) && (!(ex is global::System.IO.InvalidDataException))))) || (ex is global::System.UnauthorizedAccessException)))
                    Result.IndexReadFailed = true;
                if (Enabled)
                {
                    Incomplete(Result, ((global::System.IO.Path.GetFileName(FullPath) + "：无法完整读取元数据（") + ex.Message) + "）。");
                }
                else
                {
                    Result.Notices.Add(global::System.IO.Path.GetFileName(FullPath) + "：已禁用，无法读取元数据。");
                }
            }
            return Result;
        }
        public static void Reevaluate(TReport Report, TContext Context, global::System.Threading.CancellationToken Token)
        {
            Report.Context = Context;
            Report.Builtins = CreateBuiltins(Context);
            Report.Edges.Clear();
            Report.Issues.Clear();
            Report.ReverseDependencies.Clear();
            BuildReport(Report, Token);
            Report.Notices = Report.Notices.Distinct().ToList();
        }

        private sealed record LoaderMark(long Length, long LastWrite, string Warning, bool ViaConnector);
        private sealed class LoaderWarningSnapshot {
            public string ContextKey;
            public Dictionary<string, LoaderMark> Files = new(StringComparer.OrdinalIgnoreCase);
        }
        private static readonly ConcurrentDictionary<string, LoaderWarningSnapshot> LoaderWarnings = new(StringComparer.OrdinalIgnoreCase);
        private static string LoaderContextKey(TContext context) =>
            context.LoaderKnown + "|" + context.MinecraftVersion + "|" + context.Side + "|" +
            string.Join(";", context.LoaderVersions.OrderBy(pair => pair.Key).Select(pair => pair.Key + "=" + pair.Value));

        private static void RememberLoaderWarnings(string folder, TReport report) {
            var snapshot = new LoaderWarningSnapshot { ContextKey = LoaderContextKey(report.Context) };
            void Remember(string path, string warning, bool viaConnector) {
                try {
                    var file = new FileInfo(path);
                    if (file.Exists) snapshot.Files[FilePathKey(file.FullName)] =
                        new LoaderMark(file.Length, file.LastWriteTimeUtc.Ticks, warning, viaConnector);
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            foreach (var mod in report.Mods.Where(mod => mod.Enabled && mod.ViaConnector && !mod.IsNested))
                Remember(mod.RootPath, "", true);
            foreach (var issue in report.Issues.Where(issue => issue.KindValue == ModDependencyIssueKind.LoaderMismatch))
                Remember(issue.Owner.RootPath, "加载器不匹配\r\n" + issue.Message, false);
            if (LoaderWarnings.Count > 32) LoaderWarnings.Clear();
            LoaderWarnings[FilePathKey(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)] = snapshot;
        }

        public static string LoaderWarningFor(string folder, string path, TContext context) =>
            LoaderStatusFor(folder, path, context).Warning;

        public static (string Warning, bool ViaConnector) LoaderStatusFor(string folder, string path, TContext context) {
            if (context == null || !LoaderWarnings.TryGetValue(FilePathKey(folder).TrimEnd(Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar), out var snapshot) || snapshot.ContextKey != LoaderContextKey(context) ||
                !snapshot.Files.TryGetValue(FilePathKey(path), out var mark)) return ("", false);
            try {
                var file = new FileInfo(path);
                if (file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0 && file.Length == mark.Length &&
                    file.LastWriteTimeUtc.Ticks == mark.LastWrite) return (mark.Warning, mark.ViaConnector);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return ("", false);
        }

        private class ReadBudget
        {
            public global::System.Boolean ForceFresh, NoCache;
            public global::System.Int64 Bytes;
            public global::System.Int32 Count;
        }

        public static global::System.Boolean IsModFile(global::System.String FullPath) => ModFileDiscovery.IsModFile(FullPath);

        private static void Incomplete(TReport Report, global::System.String Message)
        {
            Report.MetadataIncomplete = true;
            if (!(Report.Notices.Contains(Message)))
                Report.Notices.Add(Message);
        }

        private static global::System.String ReadText(global::System.IO.Compression.ZipArchiveEntry Entry)
        {
            if (((Entry.Length) > (global::System.Int64)(MaxMetadataBytes)))
                throw new global::System.IO.InvalidDataException("元数据超过 1 MiB");
            using (var Stream = Entry.Open())
            using (var Reader = new global::System.IO.StreamReader(Stream, new global::System.Text.UTF8Encoding(false, true), true))
            {
                var Buffer = new global::System.Char[4096];
                var Content = new global::System.Text.StringBuilder();
                global::System.Int32 Count;
                do
                {
                    Count = Reader.Read(Buffer, 0, Buffer.Length);
                    Content.Append(Buffer, 0, Count);
                    if (((Content.Length) > (MaxMetadataBytes)))
                        throw new global::System.IO.InvalidDataException("元数据超过 1 MiB");
                }
                while (((Count) > (0)));
                return Content.ToString();
            }
        }

        private static void ReadArchive(global::System.IO.Compression.ZipArchive Archive, global::System.String RootPath, global::System.String NestedPath, global::System.Boolean Enabled, global::System.Boolean Nested, global::System.Int32 Depth, TReport Report, ReadBudget Budget, global::System.Threading.CancellationToken Token, bool fromFmlJarJar = false, Stream rootFile = null)
        {
            Token.ThrowIfCancellationRequested();
            if (IsLegacyForge(Report.Context))
            {
                global::System.Int32 Before = Report.Mods.Count;
                bool launchWrapper = ReadLegacyArchive(Archive, RootPath, NestedPath, Enabled, Nested, Depth, Report, Budget, Token);
                if (launchWrapper || ((Report.Mods.Skip(Before).Any(Value => !(Value.IsMetadataOnly))) || (!(new[] { "fabric.mod.json", "quilt.mod.json", "META-INF/mods.toml", "META-INF/neoforge.mods.toml" }.Any(Name => Archive.GetEntry(Name) is not null)))))
                    return;
                // A modern-only mod in a legacy instance still needs a loader mismatch warning.
                Report.Mods.RemoveRange(Before, (Report.Mods.Count) - (Before));
            }
            var Choices = new global::System.Collections.Generic.List<global::System.String>();
            var Loaders = Report.Context.LoaderVersions;
            if (Loaders.ContainsKey("quilt_loader"))
                Choices.Add("quilt.mod.json");
            if (((Loaders.ContainsKey("fabricloader")) || (Loaders.ContainsKey("quilt_loader"))))
                Choices.Add("fabric.mod.json");
            if (((Loaders.ContainsKey("neoforge")) && (NeoModernMetadata(Report.Context).GetValueOrDefault(true))))
                Choices.Add("META-INF/neoforge.mods.toml");
            if (((Loaders.ContainsKey("forge")) || (Loaders.ContainsKey("neoforge"))))
                Choices.Add("META-INF/mods.toml");
            // A dual Quilt/Fabric archive still supplies Fabric metadata to Connector.
            // Keep native FML descriptors first, including for unmodified Forge installs.
            if (UsesModernFml(Report.Context)) Choices.Add("fabric.mod.json");
            Choices.AddRange(new[] { "quilt.mod.json", "fabric.mod.json", "META-INF/neoforge.mods.toml", "META-INF/mods.toml", "mcmod.info", "litemod.json" });
            var Metadata = Choices.Distinct(global::System.StringComparer.Ordinal).Select(Name => Archive.GetEntry(Name)).FirstOrDefault(Entry => Entry is not null);
            if (!Nested && Metadata == null && (ReadConnectorService(Archive, RootPath, Enabled, Report, Budget, Token) ||
                ReadHpsAddon(Archive, RootPath, Enabled, Report, Budget, Token)))
                return;
            // Forge can discover a top-level ModLauncher service before it reads mod metadata.
            // A foreign descriptor does not describe that service's runtime dependencies or mod IDs.
            if (!Nested && IsModLauncherJar(RootPath) &&
                (Metadata is null || Metadata.FullName == "mcmod.info" || !LoaderAccepts(Metadata.FullName, Report.Context)) &&
                SupportsModLauncherService(Report.Context) && HasModLauncherService(Archive))
            {
                Report.Mods.Add(StartupService(RootPath, ModLauncherServicePath, LoaderDisplay(Report.Context), Enabled));
                return;
            }
            // Some typed FML bundles still ship mcmod.info for older loaders. Only
            // the declared JarJar children of these bundles supply modern mod IDs.
            bool legacyBundle = Metadata?.FullName == "mcmod.info" && UsesModernFml(Report.Context) &&
                Archive.GetEntry("META-INF/jarjar/metadata.json") != null;
            if ((Metadata is null || legacyBundle) && !IsLegacyForge(Report.Context) &&
                (Loaders.ContainsKey("forge") || Loaders.ContainsKey("neoforge")) &&
                IsModernFmlLibrary(Archive, fromFmlJarJar && !legacyBundle)) {
                var carrier = new TMod {
                    Id = Path.GetFileNameWithoutExtension(RootPath), RootPath = RootPath,
                    MetadataPath = NestedPath + "META-INF/jarjar/metadata.json", JarJarArchive = NestedPath,
                    Enabled = Enabled, IsNested = Nested, IsMetadataOnly = true
                };
                var paths = ReadJarJarPaths(Archive, carrier);
                if (carrier.JarJarDeclarations is { Count: > 0 }) Report.Mods.Add(carrier);
                ReadNestedArchives(Archive, paths, RootPath, NestedPath, Enabled, Depth, Report, Budget, Token, fromFmlJarJar: true);
                return;
            }
            if (Metadata is null)
            {
                global::System.Int32 Before = Report.Mods.Count;
                ReadLegacyArchive(Archive, RootPath, NestedPath, Enabled, Nested, Depth, Report, Budget, Token);
                foreach (var Item in Report.Mods.Skip(Before))
                    Item.IncompatibleLoader = !(LoaderAccepts("legacy", Report.Context));
                return;
            }
            var Items = new global::System.Collections.Generic.List<TMod>();
            var NestedJars = new global::System.Collections.Generic.List<global::System.String>();
            global::System.String Content = ReadText(Metadata);
            global::System.String DeclaredPlatform = "";
            bool fmlJarJar = false;
            switch ((Metadata.FullName ?? ""))
            {
                case "fabric.mod.json":
                    ReadFabricMetadata(Content, RootPath, NestedPath + Metadata.FullName, Enabled, Nested, Report, Items, NestedJars);
                    break;
                case "quilt.mod.json":
                    ReadQuiltMetadata(Content, RootPath, NestedPath + Metadata.FullName, Enabled, Nested, Report, Items, NestedJars);
                    break;
                case "META-INF/mods.toml":
                case "META-INF/neoforge.mods.toml":
                    {
                        List<TomlSection> sections = ReadForgeToml(Content);
                        DeclaredPlatform = DeclaredFmlPlatform(sections, Metadata.FullName, Report.Context);
                        global::System.Boolean IsNeo = ((DeclaredPlatform == "neoforge") || (((string.IsNullOrEmpty(DeclaredPlatform) && (Loaders.ContainsKey("neoforge"))))));
                        ReadForge(sections, Archive, RootPath, NestedPath + Metadata.FullName, Enabled, Nested, IsNeo, Items, Report);
                        fmlJarJar = true;
                        NestedJars.AddRange(ReadJarJarPaths(Archive, Items.FirstOrDefault()));
                        break;
                    }
                case "mcmod.info":
                    {
                        global::System.Int32 Before = Report.Mods.Count;
                        ReadLegacyArchive(Archive, RootPath, NestedPath, Enabled, Nested, Depth, Report, Budget, Token);
                        foreach (var Item in Report.Mods.Skip(Before))
                            Item.IncompatibleLoader = !(LoaderAccepts("legacy", Report.Context));
                        return;
                    }
                case "litemod.json":
                    {
                        var Json = global::Newtonsoft.Json.Linq.JObject.Parse(Content);
                        var Item = NewMod(Json["name"], Json["displayName"], Json["version"], RootPath, NestedPath + Metadata.FullName, "LiteLoader", Enabled, Nested);
                        Item.IconPath = ReadIconPath(Json["icon"]);
                        Items.Add(Item);
                        if (Enabled)
                            Incomplete(Report, global::System.IO.Path.GetFileName(RootPath) + "：LiteLoader 依赖可能在运行时代码中声明。");
                        break;
                    }
            }
            if (((Items.Count) == (0)))
                throw new global::System.FormatException("声明中未找到模组 ID");
            foreach (var Item in Items)
            {
                if (fmlJarJar || fromFmlJarJar) Item.JarJarArchive = NestedPath;
                Item.IncompatibleLoader = !(LoaderAccepts(Metadata.FullName, Report.Context, DeclaredPlatform));
                if (!Nested && fmlJarJar && Item.Id is ("connector" or "connectormod") &&
                    ConnectorHeaders(Archive, Report.Context) is { } connector)
                    MarkConnector(Item, connector);
                if (!Nested && Item.Id is ("optifine" or "optifabric") && Loaders.ContainsKey("fabricloader"))
                {
                    Item.OptiFabric = OptiFabricRole.Unrelated;
                    if (Items.Count == 1 && Item.Id == "optifabric" && Metadata.FullName == "fabric.mod.json" &&
                        HasClassHeader(Archive, "me/modmuss50/optifabric/mod/OptifineSetup.class") &&
                        HasClassHeader(Archive, "me/modmuss50/optifabric/mod/OptifineInjector.class"))
                        Item.OptiFabric = OptiFabricRole.Bridge;
                    if (Items.Count == 1 && Item.Id == "optifine" && Metadata.FullName == "META-INF/mods.toml" &&
                        rootFile != null && OptiFineCatalog.IsForGame(rootFile, Report.Context.MinecraftVersion))
                        Item.OptiFabric = OptiFabricRole.Input;
                }
                if (!Nested && Item.Id == "hpslib" && Metadata.FullName == "META-INF/neoforge.mods.toml")
                    Item.HpsRuntime = HasHpsRuntime(Archive, Report.Context);
                var NeoGeneration = NeoModernMetadata(Report.Context);
                if (((((Item.IncompatibleLoader) && (Loaders.ContainsKey("neoforge"))) && (NeoGeneration.HasValue)) && (new[] { "META-INF/mods.toml", "META-INF/neoforge.mods.toml" }.Contains(Metadata.FullName))))
                {
                    Item.LoaderMismatchDetail = (("此 NeoForge 版本读取 " + ((NeoGeneration.Value) ? ("META-INF/neoforge.mods.toml") : ("META-INF/mods.toml"))) + "，当前文件的声明格式不适用。");
                }
            }
            Report.Mods.AddRange((global::System.Collections.Generic.IEnumerable<TMod>)Items);
            int nestedStart = Report.Mods.Count;
            ReadNestedArchives(Archive, NestedJars, RootPath, NestedPath, Enabled, Depth, Report, Budget, Token, fmlJarJar);
            if (Items.FirstOrDefault(item => item.FabricSchema >= 0) is { } fabricParent)
                foreach (var child in Report.Mods.Skip(nestedStart).Where(item => item.FabricSchema >= 0 && item.FabricParentKey is null))
                    child.FabricParentKey = fabricParent.Key;
        }

        private static bool HasEntrypointClass(ZipArchive archive, string className) {
            if (className.Length == 0 || className.Length > 512 ||
                !Regex.IsMatch(className, @"\A[\p{L}_$][\p{L}\p{N}_$]*(?:\.[\p{L}_$][\p{L}\p{N}_$]*)*\z")) return false;
            return HasClassHeader(archive, className.Replace('.', '/') + ".class");
        }

        private static bool HasClassHeader(ZipArchive archive, string path) {
            if (archive.GetEntry(path) is not { Length: >= 10 } entry) return false;
            using Stream stream = entry.Open();
            Span<byte> header = stackalloc byte[4];
            ReadOnlySpan<byte> classMagic = [0xCA, 0xFE, 0xBA, 0xBE];
            return stream.ReadAtLeast(header, header.Length, false) == header.Length &&
                header.SequenceEqual(classMagic);
        }

        private static TMod StartupService(string rootPath, string metadataPath, string loader, bool enabled) => new() {
            Id = Path.GetFileNameWithoutExtension(rootPath), RootPath = rootPath, MetadataPath = metadataPath,
            Format = loader, Enabled = enabled, IsMetadataOnly = true
        };

        private static void ReadNestedArchives(global::System.IO.Compression.ZipArchive Archive, global::System.Collections.Generic.IEnumerable<global::System.String> NestedJars, global::System.String RootPath, global::System.String NestedPath, global::System.Boolean Enabled, global::System.Int32 Depth, TReport Report, ReadBudget Budget, global::System.Threading.CancellationToken Token, bool fromFmlJarJar = false)
        {
            foreach (var EntryName in NestedJars.Distinct(global::System.StringComparer.Ordinal))
            {
                Token.ThrowIfCancellationRequested();
                global::System.String[] Parts = EntryName.Replace('\\', '/').Split('/');
                if (((EntryName.StartsWith("/", global::System.StringComparison.Ordinal)) || (Parts.Any(Part => ((Part == "..") || string.IsNullOrEmpty(Part))))))
                {
                    if (Enabled)
                        Incomplete(Report, global::System.IO.Path.GetFileName(RootPath) + "：跳过不安全的内嵌路径。");
                    continue;
                }
                var Jar = Archive.GetEntry(EntryName);
                if (Jar is null)
                {
                    if (Enabled)
                        Incomplete(Report, (global::System.IO.Path.GetFileName(RootPath) + "：声明的内嵌文件不存在：") + EntryName);
                    continue;
                }
                if (((((Depth) >= (MaxNestedDepth)) || ((Budget.Count) >= (MaxNestedCount))) || ((Jar.Length) > ((MaxNestedBytes) - (Budget.Bytes)))))
                {
                    if (Enabled)
                        Incomplete(Report, global::System.IO.Path.GetFileName(RootPath) + "：内嵌模组达到读取上限。");
                    continue;
                }
                Budget.Bytes += Jar.Length;
                Budget.Count += 1;
                try
                {
                    using (var Buffer = new global::System.IO.MemoryStream())
                    {
                        using (var Input = Jar.Open())
                        {
                            var Bytes = new global::System.Byte[8192];
                            global::System.Int32 Count;
                            global::System.Int64 Remaining = Jar.Length;
                            do
                            {
                                Count = Input.Read(Bytes, 0, (global::System.Int32)global::System.Math.Min((global::System.Int64)Bytes.Length, (Remaining) + 1L));
                                if (((global::System.Int64)(Count) > (Remaining)))
                                    throw new global::System.IO.InvalidDataException("内嵌文件长度与声明不符");
                                Buffer.Write(Bytes, 0, Count);
                                Remaining -= (global::System.Int64)Count;
                            }
                            while (((Count) > (0)));
                        }
                        Buffer.Position = 0L;
                        using (var Inner = new global::System.IO.Compression.ZipArchive(Buffer, global::System.IO.Compression.ZipArchiveMode.Read, true))
                        {
                            ReadArchive(Inner, RootPath, (NestedPath + EntryName) + "!", Enabled, true, (Depth) + (1), Report, Budget, Token, fromFmlJarJar);
                        }
                    }
                }
                catch (global::System.OperationCanceledException )
                {
                    throw;
                }
                catch (global::System.Exception ex) when ((((((ex is global::System.IO.IOException) || (ex is global::System.IO.InvalidDataException)) || (ex is global::Newtonsoft.Json.JsonException)) || (ex is global::System.FormatException)) || (ex is global::System.Text.DecoderFallbackException)))
                {
                    if (Enabled)
                        Incomplete(Report, ((global::System.IO.Path.GetFileName(RootPath) + "!") + EntryName) + "：无法完整读取内嵌模组。");
                }
            }
        }

        private static TMod NewMod(global::Newtonsoft.Json.Linq.JToken Id, global::Newtonsoft.Json.Linq.JToken Name, global::Newtonsoft.Json.Linq.JToken Version, global::System.String RootPath, global::System.String MetadataPath, global::System.String Format, global::System.Boolean Enabled, global::System.Boolean Nested)
        {
            global::System.String ModId = Text(Id);
            if (!(global::System.Text.RegularExpressions.Regex.IsMatch(ModId, "^[A-Za-z0-9_.-]+$")))
                throw new global::System.FormatException("模组 ID 无效");
            return new TMod()
            {
                Id = ModId,
                Name = string.IsNullOrEmpty(Text(Name)) ? (ModId) : (Text(Name)),
                Version = Text(Version),
                RootPath = RootPath,
                MetadataPath = MetadataPath,
                Format = Format,
                Enabled = Enabled,
                IsNested = Nested
            };
        }

        private static void ReadDisplayOwnership(TMod Item, global::Newtonsoft.Json.Linq.JObject Custom, global::Newtonsoft.Json.Linq.JObject Contact)
        {
            var Parent = (Custom?["modmenu"] as global::Newtonsoft.Json.Linq.JObject)?["parent"];
            if (Parent is global::Newtonsoft.Json.Linq.JObject)
                Parent = Parent["id"];
            if ((global::System.Boolean)(((Parent?.Type) is { } arg1) && ((arg1) == (global::Newtonsoft.Json.Linq.JTokenType.String))))
                Item.DisplayParentId = Text(Parent);
            var Generated = Custom?["fabric-loom:generated"];
            Item.IsGeneratedLibrary = ((Generated is not null && (Generated.Type == global::Newtonsoft.Json.Linq.JTokenType.Boolean)) && (Generated.Value<bool>()));
            var Source = Contact?["sources"];
            global::System.Uri Address = (global::System.Uri)null;
            if (((((Source is null || (Source.Type != global::Newtonsoft.Json.Linq.JTokenType.String)) || (!(global::System.Uri.TryCreate(Text(Source), global::System.UriKind.Absolute, out Address)))) || (!(new[] { "http", "https" }.Contains(Address.Scheme)))) || (Address.AbsolutePath == "/")))
                return;
            // Compare the declared project path, never a shared homepage, author or mod-name prefix.
            Item.SourceProject = ((Address.IdnHost.ToLowerInvariant() + ((Address.IsDefaultPort) ? ("") : (":" + Address.Port))) + Address.AbsolutePath.TrimEnd('/'));
            if (Item.SourceProject.EndsWith(".git", global::System.StringComparison.Ordinal))
                Item.SourceProject = Item.SourceProject.Substring(0, (Item.SourceProject.Length) - (4));
        }

        public static global::System.Collections.Generic.List<TMod> EmbeddedModsForDisplay(TReport Report, global::System.String FullPath)
        {
            var FileMods = Report.Mods.Where(Item => ((SameFilePath(Item.RootPath, FullPath)) && (!(Item.IsMetadataOnly)))).ToList();
            return FileMods.Where(Item => (((((((Item.IsNested) && (Item.Enabled)) && (!(Item.IsBuiltin))) && (!(Item.IsCandidate))) && (!(Item.IncompatibleLoader))) && (SideApplies(Item.Side, Report.Context))) && (!(IsInternalDisplayModule(Item, FileMods))))).ToList();
        }

        private static global::System.Boolean IsInternalDisplayModule(TMod Item, global::System.Collections.Generic.List<TMod> FileMods)
        {
            if (((Item.IsGeneratedLibrary) || (IsInternalLoaderId(Item.Id))))
                return true;
            global::System.String Prefix = ArchivePrefix(Item);
            var Ancestors = FileMods.Where(Parent => (!Object.ReferenceEquals((Parent), Item) && ((((!(Parent.IsNested)) || (((((ArchivePrefix(Parent).Length) < (Prefix.Length)) && (Prefix.StartsWith(ArchivePrefix(Parent), global::System.StringComparison.Ordinal))))))))));
            return Ancestors.Any(Parent => (((((!(global::System.String.IsNullOrEmpty(Item.DisplayParentId))) && (Identities(Parent).ContainsKey(Item.DisplayParentId))))) || ((((!(global::System.String.IsNullOrEmpty(Item.SourceProject))) && (global::System.String.Equals(Item.SourceProject, Parent.SourceProject, global::System.StringComparison.Ordinal)))))));
        }

        private static global::System.String ArchivePrefix(TMod Item)
        {
            global::System.String Metadata = (Item.MetadataPath) ?? ("");
            return Metadata.Substring(0, (Metadata.LastIndexOf('!')) + (1));
        }

        private static global::System.String Text(global::Newtonsoft.Json.Linq.JToken Value)
        {
            return (Value is null || (Value.Type == global::Newtonsoft.Json.Linq.JTokenType.Null)) ? ("") : (Value.ToString());
        }
        private static global::System.Collections.Generic.IEnumerable<global::Newtonsoft.Json.Linq.JToken> ArrayValues(global::Newtonsoft.Json.Linq.JToken Value)
        {
            return (Value is global::Newtonsoft.Json.Linq.JArray) ? (((global::Newtonsoft.Json.Linq.JArray)(Value)).AsEnumerable()) : (global::System.Linq.Enumerable.Empty<JToken>());
        }
        private static global::System.String ReadIconPath(global::Newtonsoft.Json.Linq.JToken Value)
        {
            if (Value is global::Newtonsoft.Json.Linq.JObject)
            {
                Value = ((global::Newtonsoft.Json.Linq.JObject)(Value)).Properties().OrderBy(Item =>
                    {
                        global::System.Int32 Size;
                        return ((global::System.Int32.TryParse(Item.Name, out Size)) && ((Size) >= (32))) ? (Size) : (global::System.Int32.MaxValue);
                    }).Select(Item => Item.Value).FirstOrDefault();
            }
            if ((Value is null || (Value.Type != global::Newtonsoft.Json.Linq.JTokenType.String)))
                return "";
            global::System.String Name = Text(Value).Replace('\\', '/');
            if ((((Name.StartsWith("/", global::System.StringComparison.Ordinal)) || (Name.Contains(":"))) || (Name.Split('/').Any(Part => (((Part == "..") || string.IsNullOrEmpty(Part)) || (Part == "."))))))
                return "";
            return Name;
        }

        private static global::System.String ReadSide(global::Newtonsoft.Json.Linq.JToken Value)
        {
            if (Value is global::Newtonsoft.Json.Linq.JArray)
            {
                var Values = ((global::Newtonsoft.Json.Linq.JArray)(Value)).Select(Item => Text(Item)).ToList();
                if (((Values.Contains("*")) || ((((Values.Contains("client")) && (Values.Contains("server")))))))
                    return "*";
                return global::System.String.Join(",", Values);
            }
            return (string.IsNullOrEmpty(Text(Value)) ? ("*") : (Text(Value))).ToLowerInvariant().Replace("dedicated_server", "server");
        }
        private static global::System.Boolean SideApplies(global::System.String Side, TContext Context)
        {
            return ((((Side == "*") || string.IsNullOrEmpty(Side)) || (Side == "both")) || (Side.Split(',').Contains(((Context.Side) ?? ("client")).ToLowerInvariant())));
        }

        // Only direct keys in the FML schema have meaning;
        // a dependency-shaped string, nested publisher table or literal dotted key is not an edge.
        private sealed record TomlSection(string Name, TomlTable Values);
        private static readonly TomlSerializerOptions FmlTomlOptions = new() {
            MaxDepth = 32, DuplicateKeyHandling = TomlDuplicateKeyHandling.Error, PropertyNameCaseInsensitive = false
        };

        private class LegacyCacheEntry
        {
            public global::System.Collections.Generic.List<TMod> Mods;
            public global::System.Collections.Generic.List<global::System.String> Notices;
            public bool LaunchWrapper;
        }
        private static readonly global::System.Collections.Concurrent.ConcurrentDictionary<global::System.String, LegacyCacheEntry> LegacyCache = new global::System.Collections.Concurrent.ConcurrentDictionary<global::System.String, LegacyCacheEntry>(global::System.StringComparer.OrdinalIgnoreCase);

        // A signed JAR can have megabytes of per-entry digests after the first
        // blank line. Bound just the main section, without inflating the rest.
        private static string ReadManifestMainSection(ZipArchiveEntry manifest) {
            using var input = manifest.Open();
            using var main = new MemoryStream();
            Span<byte> buffer = stackalloc byte[4096];
            bool empty = true, lastCr = false;
            int read;
            while ((read = input.Read(buffer)) > 0) {
                int end = 0;
                for (; end < read; end++) {
                    byte b = buffer[end];
                    if (b == '\n' && lastCr) { lastCr = false; continue; }
                    lastCr = b == '\r';
                    bool newline = lastCr || b == '\n';
                    if (newline && empty) break;
                    empty = newline;
                }
                if (main.Length + end > MaxMetadataBytes) throw new InvalidDataException("清单主节超过 1 MiB");
                main.Write(buffer[..end]);
                if (end < read) break;
            }
            // java.util.jar folds header values by byte count. A continuation
            // may split a UTF-8 character. Unfold before strict decoding, while
            // keeping the 1 MiB limit on the original (folded) section above.
            byte[] bytes = main.GetBuffer();
            int length = (int)main.Length, written = 0;
            for (int i = 0; i < length; i++) {
                byte b = bytes[i];
                if (b == '\r' || b == '\n') {
                    if (b == '\r' && i + 1 < length && bytes[i + 1] == '\n') i++;
                    if (i + 1 < length && bytes[i + 1] == ' ') { i++; continue; }
                    b = (byte)'\n';
                }
                bytes[written++] = b;
            }
            return new UTF8Encoding(false, true).GetString(bytes, 0, written).TrimStart('\uFEFF');
        }

        private static Dictionary<string, string> ReadManifestHeaders(ZipArchive archive) {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var manifest = archive.GetEntry("META-INF/MANIFEST.MF");
            if (manifest is null) return headers;
            foreach (string line in ReadManifestMainSection(manifest).Split('\n')) {
                if (string.IsNullOrWhiteSpace(line)) break;
                int colon = line.IndexOf(':');
                if (colon > 0) headers[line[..colon]] = line[(colon + 1)..].Trim();
            }
            return headers;
        }

}
