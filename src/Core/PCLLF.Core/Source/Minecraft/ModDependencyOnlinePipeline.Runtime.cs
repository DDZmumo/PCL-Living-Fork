// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public sealed partial class ModDependencyOnlinePipeline<TContext,TMod,TDependency,TEdge,TIssue,TImpact,TReport,TOnlineProject,TOnlineDependency,TOnlineFile,TOptions,TCache> {
    // Only a non-mod library carrier with one direct, selected payload can
    // identify its project by an embedded ID. Ordinary mods also bundle unrelated libraries.
    private static IEnumerable<TMod> ProjectModules(IEnumerable<TMod> source) {
        var mods = source.ToArray();
        var roots = mods.Where(mod => !mod.IsNested).ToArray();
        if (roots is [{ IsMetadataOnly: true, JarJarDeclarations: [{ Present: true } payload] }] &&
            mods.Where(mod => mod.IsNested && mod.JarJarArchive == payload.Path + "!").ToArray()
                is [{ JarJarSelected: true, IsMetadataOnly: false, IncompatibleLoader: false } child])
            return [child];
        return roots.Where(mod => !mod.IsMetadataOnly && !mod.IncompatibleLoader);
    }

    // A remote project's loader ID is established by a content-verified archive,
    // never by its title, slug, filename, author or source repository.
    private static void VerifyRuntimeIdentities(Session work, bool runtimeOptionalOnly = false) {
        if (work.ArchiveRequest is null || !work.Report.Context.LoaderKnown ||
            ModDependencyInspection<TContext,TMod,TDependency,TEdge,TIssue,TImpact,TReport,TOnlineProject,TOnlineDependency,TOnlineFile>.IsLegacyForge(work.Report.Context)) return;
        var localProviders = work.Report.Edges.Where(edge => edge.Owner.Enabled &&
                edge.Requirement.KindValue is not (ModDependencyKind.Conflict or ModDependencyKind.Incompatible) && edge.Evaluated &&
                edge.StateValue == ModDependencyMatchState.Satisfied && (edge.RuntimeOptionalBy != null ||
                    (!runtimeOptionalOnly && !edge.ConditionBypassed && edge.Providers.Any(provider => !provider.IsBuiltin && provider.Enabled && !provider.IncompatibleLoader))))
            .ToLookup(edge => ModDependencyInspection<TContext,TMod,TDependency,TEdge,TIssue,TImpact,TReport,TOnlineProject,TOnlineDependency,TOnlineFile>.FilePathKey(edge.Owner.RootPath), StringComparer.OrdinalIgnoreCase);
        bool Alternative(TDependency dependency) => dependency.Children.Count > 0 &&
            (dependency.Join == "any" || dependency.Children.Any(Alternative));
        // Give explicit replacement/alternative declarations the bounded proof
        // budget before unrelated project-ID gaps; reuse every cached proof.
        var candidates = work.Report.OnlineFiles.Where(file => file.Enabled && file.IsSupplementTarget)
            .Select(file => new { File = file, Edges = localProviders[ModDependencyInspection<TContext,TMod,TDependency,TEdge,TIssue,TImpact,TReport,TOnlineProject,TOnlineDependency,TOnlineFile>.FilePathKey(file.FullPath)].ToArray() })
            .Where(value => value.Edges.Length > 0)
            .OrderByDescending(value => value.Edges.Any(edge => edge.RuntimeOptionalBy != null || Alternative(edge.Requirement) || edge.Providers.Any(provider =>
                provider.Provides.Keys.Any(id => id != provider.Id && ModDependencyInspection<TContext,TMod,TDependency,TEdge,TIssue,TImpact,TReport,TOnlineProject,TOnlineDependency,TOnlineFile>.DependencyMentions(edge.Requirement,new[] { id })))));
        foreach (var candidate in candidates) {
            var file = candidate.File;
            var referenceContext = work.Report.Context;
            bool bridged = candidate.Edges.Any(edge => edge.Owner.ViaConnector);
            if (bridged) {
                referenceContext = new TContext { LoaderKnown = true, MinecraftVersion = work.Report.Context.MinecraftVersion,
                    Side = work.Report.Context.Side, JavaVersion = work.Report.Context.JavaVersion };
                referenceContext.LoaderVersions["fabricloader"] = work.Report.Mods.FirstOrDefault(m =>
                    m.SinytraConnector && m.ConnectorActive)?.ConnectorLoaderVersion;
            }
            foreach (var requirement in file.Matches.Where(match => match.IsExact).SelectMany(match => match.Dependencies)
                .Where(requirement => requirement.Kind == "required" && requirement.EnabledPaths.Count == 0 && requirement.VerifiedLoaderIds.Count == 0 &&
                    (!runtimeOptionalOnly || string.IsNullOrEmpty(requirement.VersionId)))) {
                string scope = referenceContext.MinecraftVersion + "|" + string.Join(",",referenceContext.LoaderVersions.Keys.OrderBy(key=>key,StringComparer.Ordinal));
                string key = "loader-ids|"+requirement.Platform+"|"+requirement.ProjectId+"|"+requirement.VersionId+"|"+scope;
                if (work.Cache.Read(key,work.Now()) is JArray saved) {
                    requirement.VerifiedLoaderIds.AddRange(saved.OfType<JValue>().Select(value=>value.Value as string).OfType<string>().Where(value=>!string.IsNullOrWhiteSpace(value)));
                    continue;
                }
                if (ModDependencyInspection<TContext,TMod,TDependency,TEdge,TIssue,TImpact,TReport,TOnlineProject,TOnlineDependency,TOnlineFile>
                    .RuntimeProvidersForPlatformDependency(work.Report, file.FullPath, requirement).Count != 0) continue;
                if (work.ArchiveReads >= 2) {
                    work.Report.OnlineIncomplete = true;
                    continue;
                }
                work.Check();
                try {
                    JToken? version = ReferenceVersion(requirement,work,referenceContext);
                    JObject? archive = ReferenceFile(requirement,version);
                    if (archive is null) continue;
                    string url = (string?)archive["url"] ?? "";
                    long size = (long?)archive["size"] ?? 0;
                    string hash = (string?)archive["hash"] ?? "";
                    // A verified SHA-1 already present locally also bridges an exact file
                    // published on the other catalog. No second archive download is needed.
                    if (hash.Length == 40 && hash.All(Uri.IsHexDigit) && size > 0) {
                        var local = work.Report.OnlineFiles.FirstOrDefault(item => item.Enabled &&
                            string.Equals(item.Sha1, hash, StringComparison.OrdinalIgnoreCase));
                        if (local != null) {
                            var idsHere = ProjectModules(work.Report.Mods.Where(mod => mod.Enabled && (!bridged || mod.ViaConnector) &&
                                string.Equals(mod.RootPath, local.FullPath, StringComparison.OrdinalIgnoreCase)))
                                .Select(mod => mod.Id).Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToArray();
                            if (idsHere.Length > 0) {
                                requirement.VerifiedLoaderIds.AddRange(idsHere);
                                work.Cache.Write(key, new JArray(idsHere), work.Now(), work.Lifetime(true));
                                continue;
                            }
                        }
                    }
                    if (size <= 0 || size > 4L*1024*1024 || !ModDependencyTransport.IsAllowedArchive(url) ||
                        hash.Length is not (32 or 40 or 128) || hash.Any(value=>!Uri.IsHexDigit(value))) continue;
                    if (work.Report.OnlineRequests >= Math.Max(1,Math.Min(work.Options.RefreshAllFiles ? 256 : 20,work.Options.MaxRequests)))
                        throw new LookupBudgetException();
                    work.ArchiveReads++; work.Report.OnlineRequests++;
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(work.Deadline.Token);
                    deadline.CancelAfter(Math.Max(50,Math.Min(3000,work.Options.RequestTimeoutMs)));
                    byte[]? bytes = work.ArchiveRequest(url,size,deadline.Token);
                    work.Check();
                    if (bytes is null || bytes.LongLength != size) throw new InvalidDataException("Metadata archive size mismatch.");
                    string actual = Convert.ToHexString(hash.Length == 32 ? MD5.HashData(bytes) : hash.Length == 40 ? SHA1.HashData(bytes) : SHA512.HashData(bytes));
                    if (!actual.Equals(hash,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Metadata archive hash mismatch.");
                    var parsed = ModDependencyInspection<TContext,TMod,TDependency,TEdge,TIssue,TImpact,TReport,TOnlineProject,TOnlineDependency,TOnlineFile>
                        .ReadArchiveBytes(bytes,referenceContext,work.Deadline.Token);
                    // Old manifest/core-plugin hints may be inconclusive while a
                    // modern top-level descriptor still proves the project's ID.
                    string[] ids = ProjectModules(parsed.Mods).Where(mod =>
                        new[] { "Fabric", "Quilt", "Forge", "NeoForge" }.Contains(mod.Format,StringComparer.Ordinal) && !string.IsNullOrWhiteSpace(mod.Id))
                        .SelectMany(mod=>ModDependencyInspection<TContext,TMod,TDependency,TEdge,TIssue,TImpact,TReport,TOnlineProject,TOnlineDependency,TOnlineFile>.Identities(mod).Keys).Distinct(StringComparer.Ordinal).ToArray();
                    requirement.VerifiedLoaderIds.AddRange(ids);
                    work.Cache.Write(key,new JArray(ids),work.Now(),work.Lifetime(true));
                } catch (OperationCanceledException) {
                    work.Check();
                    work.Report.OnlineIncomplete = true;
                    work.Cache.Write(key,new JArray(),work.Now(),TimeSpan.FromSeconds(30));
                    work.Note("部分跨平台前置的元数据验证超时，保留原始声明供核对。");
                } catch (Exception error) when (error is IOException || error is HttpRequestException || error is JsonException ||
                    error is FormatException || error is ArgumentException || error is InvalidOperationException || error is OverflowException) {
                    work.Report.OnlineIncomplete = true;
                    work.Cache.Write(key,new JArray(),work.Now(),TimeSpan.FromSeconds(30));
                    work.Note("部分跨平台前置的元数据未能验证，保留原始声明供核对。");
                }
            }
        }
    }
    private static JToken? ReferenceVersion(TOnlineDependency requirement,Session work,TContext referenceContext) {
        string platform=requirement.Platform, project=requirement.ProjectId ?? "";
        string game=work.Report.Context.MinecraftVersion ?? "";
        if (platform == "Modrinth" && ValidModrinthId(project)) {
            if (ValidModrinthId(requirement.VersionId)) {
                JToken? version=work.Cache.Read("archive-version|Modrinth|"+requirement.VersionId,work.Now()) ??
                    work.Ask(platform,"https://api.modrinth.com/v2/version/"+Uri.EscapeDataString(requirement.VersionId),HttpMethod.Get,null!);
                return S(version?["project_id"]) == project && S(version?["id"]) == requirement.VersionId ? version : null;
            }
            if (game.Length==0) return null;
            JToken? versions=work.Ask(platform,"https://api.modrinth.com/v2/project/"+Uri.EscapeDataString(project)+"/version?game_versions="+
                Uri.EscapeDataString(new JArray(game).ToString(Formatting.None)),HttpMethod.Get,null!);
            return A(versions).FirstOrDefault(version => S(version["project_id"])==project &&
                A(version["loaders"]).Any(loader=>referenceContext.LoaderVersions.Keys.Any(key=>LoaderMatches(key,S(loader)))));
        }
        if (platform == "CurseForge" && ValidCurseForgeId(project) && game.Length>0) {
            JToken? versions=work.Ask(platform,"https://api.curseforge.com/v1/mods/"+project+"/files?gameVersion="+Uri.EscapeDataString(game)+"&pageSize=50",HttpMethod.Get,null!);
            return A(versions?["data"]).FirstOrDefault(version=>S(version["modId"])==project &&
                A(version["gameVersions"]).Any(loader=>referenceContext.LoaderVersions.Keys.Any(key=>LoaderMatches(key,S(loader)))));
        }
        return null;
    }
    private static bool LoaderMatches(string key,string loader) => key.Equals(loader,StringComparison.OrdinalIgnoreCase) ||
        key=="fabricloader" && loader.Equals("fabric",StringComparison.OrdinalIgnoreCase) ||
        key=="quilt_loader" && loader.Equals("quilt",StringComparison.OrdinalIgnoreCase);
    private static JObject? ReferenceFile(TOnlineDependency requirement,JToken? version) {
        if (version is null) return null;
        if (requirement.Platform=="Modrinth") {
            JToken? file=A(version["files"]).OrderByDescending(file=>(bool?)file["primary"]==true)
                .FirstOrDefault(file=>(long?)file["size"] is >0 and <=4L*1024*1024 && !string.IsNullOrWhiteSpace((string?)file["hashes"]?["sha1"]));
            return file is null ? null : new JObject { ["url"]=file["url"], ["size"]=file["size"], ["hash"]=file["hashes"]!["sha1"] };
        }
        JToken? hash=A(version["hashes"]).FirstOrDefault(hash=>(int?)hash["algo"]==1) ?? A(version["hashes"]).FirstOrDefault(hash=>(int?)hash["algo"]==2);
        return hash is null ? null : new JObject { ["url"]=version["downloadUrl"], ["size"]=version["fileLength"], ["hash"]=hash["value"] };
    }
}
