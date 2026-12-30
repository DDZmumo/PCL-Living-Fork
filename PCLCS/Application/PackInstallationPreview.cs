// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS.Applications;

/// <summary>A detached author plan for review. The initiating worker keeps the original validated operations.</summary>
public sealed class PackInstallationPreview {
    private sealed class Package : PackUpdatePackageData<PackUpdateFileData> { }
    private sealed class Change : PackUpdateChangeData<PackUpdateFileData> { }
    private sealed class Plan : PackUpdatePlanData<Package, Change> { }

    private readonly Plan snapshot;
    private readonly Guid id = Guid.NewGuid();
    public string Minecraft { get; }
    public IReadOnlyDictionary<ModLoaders, string> Loaders { get; }

    private PackInstallationPreview(Plan snapshot, McVersion current) {
        this.snapshot = snapshot;
        Minecraft = current.VanillaName;
        Loaders = new System.Collections.ObjectModel.ReadOnlyDictionary<ModLoaders, string>(new Dictionary<ModLoaders, string>(current.ModLoaderVersions));
    }

    public static PackInstallationPreview Capture<TFile, TPackage, TChange>(
        PackUpdatePlanData<TPackage, TChange> plan, McVersion current)
        where TFile : PackUpdateFileData where TPackage : PackUpdatePackageData<TFile> where TChange : PackUpdateChangeData<TFile> =>
        new(Copy<TFile, TPackage, TChange, PackUpdateFileData, Package, Change, Plan>(plan), current);

    public TPlan Open<TFile, TPackage, TChange, TPlan>()
        where TFile : PackUpdateFileData, new() where TPackage : PackUpdatePackageData<TFile>, new()
        where TChange : PackUpdateChangeData<TFile>, new() where TPlan : PackUpdatePlanData<TPackage, TChange>, new() =>
        Copy<PackUpdateFileData, Package, Change, TFile, TPackage, TChange, TPlan>(snapshot);

    // The views use their own closed generic DTOs. Never retain either Main
    // assembly's callbacks, download descriptors, or controls in the session.
    private static TPlan Copy<TSource, TPackageSource, TChangeSource, TFile, TPackage, TChange, TPlan>(
        PackUpdatePlanData<TPackageSource, TChangeSource> source)
        where TSource : PackUpdateFileData where TPackageSource : PackUpdatePackageData<TSource>
        where TChangeSource : PackUpdateChangeData<TSource>
        where TFile : PackUpdateFileData, new() where TPackage : PackUpdatePackageData<TFile>, new()
        where TChange : PackUpdateChangeData<TFile>, new() where TPlan : PackUpdatePlanData<TPackage, TChange>, new() {
        var files = new Dictionary<TSource, TFile>(ReferenceEqualityComparer.Instance);
        var changes = new Dictionary<TChangeSource, TChange>(ReferenceEqualityComparer.Instance);
        TFile CopyFile(TSource file) {
            if (files.TryGetValue(file, out var existing)) return existing;
            return files[file] = new TFile {
                Relative = file.Relative, Hash = file.Hash, Identity = file.Identity, FileIdentity = file.FileIdentity,
                Payload = file.Payload, OptionalFile = file.OptionalFile
            };
        }
        TChange CopyChange(TChangeSource change) {
            if (changes.TryGetValue(change, out var existing)) return existing;
            return changes[change] = new TChange {
                Relative = change.Relative, Before = change.Before, BaselineRelative = change.BaselineRelative,
                LocalRelative = change.LocalRelative, TargetBefore = change.TargetBefore,
                Incoming = change.Incoming is null ? null : CopyFile(change.Incoming),
                Conflict = change.Conflict, AllowPreserveAuthor = change.AllowPreserveAuthor,
                Operation = change.Operation, Association = change.Association, KeepDisabled = change.KeepDisabled,
                PersonalCompatible = change.PersonalCompatible, PersonalComponentMatched = change.PersonalComponentMatched,
                PreviewOnly = change.PreviewOnly, DisableAfterUpdate = change.DisableAfterUpdate,
                PreviewAuthorRepair = change.PreviewAuthorRepair, DisabledDestination = change.DisabledDestination,
                Reason = change.Reason, Ownership = change.Ownership, DisplayOnly = change.DisplayOnly,
                AllowAuthor = change.AllowAuthor, Choice = change.Choice, ConfigurationMerge = change.ConfigurationMerge,
                AuthorConfigurationKeys = change.AuthorConfigurationKeys is null ? null : new(change.AuthorConfigurationKeys, StringComparer.Ordinal),
                Candidates = new(change.Candidates)
            };
        }
        var package = source.Package ?? throw new IOException("整合包预览缺少更新来源。");
        return new TPlan {
            Root = source.Root, ConfigurationStage = source.ConfigurationStage, PolicyPreviewOnly = source.PolicyPreviewOnly,
            Package = new TPackage {
                Name = package.Name, Version = package.Version, Minecraft = package.Minecraft, Loaders = new(package.Loaders),
                Files = package.Files.ToDictionary(pair => pair.Key, pair => CopyFile(pair.Value), StringComparer.OrdinalIgnoreCase),
                Source = (JObject?)package.Source?.DeepClone()
            },
            Changes = source.Changes.Select(CopyChange).ToList(), PreviewChanges = source.PreviewChanges.Select(CopyChange).ToList(),
            Baseline = (JObject?)source.Baseline?.DeepClone(), Snapshot = new(source.Snapshot, StringComparer.OrdinalIgnoreCase),
            ObservedModFiles = new(source.ObservedModFiles, StringComparer.OrdinalIgnoreCase),
            Warnings = new(source.Warnings), RuntimeWarnings = new(source.RuntimeWarnings)
        };
    }

    internal sealed record RowChoice(PackUpdateChoice Choice, bool KeepDisabled, bool DisableAfterUpdate, bool Repair, string[]? Keys);
    public sealed class Decisions {
        internal Guid ReviewId { get; }
        internal RowChoice[] Rows { get; }
        internal Decisions(Guid reviewId, RowChoice[] rows) { ReviewId = reviewId; Rows = rows; }
    }

    private TChange[] Compare<TFile, TPackage, TChange>(PackUpdatePlanData<TPackage, TChange> plan)
        where TFile : PackUpdateFileData where TPackage : PackUpdatePackageData<TFile> where TChange : PackUpdateChangeData<TFile> {
        if (snapshot.PolicyPreviewOnly || plan.PolicyPreviewOnly || plan.Root != snapshot.Root ||
            plan.Changes.Count != snapshot.Changes.Count || plan.PreviewChanges.Count != snapshot.PreviewChanges.Count)
            throw new IOException("整合包预览未授权修改，或更新计划已变化。");
        var actual = plan.Changes.Concat(plan.PreviewChanges).ToArray();
        int index = 0;
        foreach (var expected in snapshot.Changes.Concat(snapshot.PreviewChanges)) {
            var item = actual[index++];
            if (item.Operation != expected.Operation || item.Relative != expected.Relative ||
                item.Before != expected.Before || item.LocalRelative != expected.LocalRelative ||
                item.Incoming?.Hash != expected.Incoming?.Hash || item.Incoming?.Relative != expected.Incoming?.Relative)
                throw new IOException("所选整合包文件与原更新计划不一致。");
        }
        return actual;
    }

    public Decisions ReadChoices<TFile, TPackage, TChange>(PackUpdatePlanData<TPackage, TChange> reviewed)
        where TFile : PackUpdateFileData where TPackage : PackUpdatePackageData<TFile> where TChange : PackUpdateChangeData<TFile> {
        var rows = Compare<TFile, TPackage, TChange>(reviewed);
        return new(id, rows.Select(item => new RowChoice(item.Choice, item.KeepDisabled, item.DisableAfterUpdate,
            item.PreviewAuthorRepair, item.AuthorConfigurationKeys?.ToArray())).ToArray());
    }

    public void ApplyChoices<TFile, TPackage, TChange>(PackUpdatePlanData<TPackage, TChange> original, Decisions decisions)
        where TFile : PackUpdateFileData where TPackage : PackUpdatePackageData<TFile> where TChange : PackUpdateChangeData<TFile> {
        if (decisions.ReviewId != id) throw new IOException("不能使用另一次整合包预览的选择。");
        var rows = Compare<TFile, TPackage, TChange>(original);
        for (int i = 0; i < rows.Length; i++) {
            var item = rows[i];
            var choice = decisions.Rows[i];
            if (!Enum.IsDefined(choice.Choice) || (item.AuthorConfigurationKeys is null) != (choice.Keys is null) ||
                choice.Keys != null && (item.ConfigurationMerge == null ||
                    choice.Keys.Except(item.ConfigurationMerge.Conflicts.Select(conflict => conflict.Key), StringComparer.Ordinal).Any()))
                throw new IOException("整合包预览包含未提供的配置选项。");
        }
        // Only explicit choices cross back. The producer reruns its original
        // dependency, policy, file and transaction checks before writing.
        for (int i = 0; i < rows.Length; i++) {
            var item = rows[i];
            var choice = decisions.Rows[i];
            item.Choice = choice.Choice;
            item.KeepDisabled = choice.KeepDisabled;
            item.DisableAfterUpdate = choice.DisableAfterUpdate;
            item.PreviewAuthorRepair = choice.Repair;
            item.AuthorConfigurationKeys = choice.Keys == null ? null : new(choice.Keys, StringComparer.Ordinal);
        }
        original.AllowUnverifiedDependencies = false;
    }
}
