#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PCLCS;
using PCLLF.MMCC.Core;

namespace PCL;

// Original LF Main integration; governed by the repository LICENCE.
public enum MmcLaunchJavaState { CurrentView, VariantRequired }
public sealed record MmcLaunchJavaSelection(Java Java, MmcRuntimeEnvironment Environment, MmcRuntimeJavaSnapshot RuntimeJava) {
    public MmcLaunchJavaState State { get; init; }
    public bool RequiresVariantAdoption => State == MmcLaunchJavaState.VariantRequired;
    public MmcCompiledProfile CompiledProfile { get; init; } = null!;
    public ImmutableArray<MmcDiagnostic> Diagnostics { get; init; } = [];
}
public sealed class MmcLaunchJavaException(string code, string message) : InvalidOperationException(message) {
    public string Code { get; } = code;
}

/// <summary>Read-only selection/probing before session admission. No ordinary MC/Forge inference, preference reset, installation or catalogue mutation.</summary>
public static class MmcLaunchJava {
    public static Task<MmcLaunchJavaSelection> SelectAsync(ModMinecraft.McInstance instance, MmcInstanceDefinition definition,
        MmcResolvedProfile resolved, MmcLaunchJavaPreference preference, CancellationToken token,
        ImmutableArray<MmcJavaConstraint> accountConstraints = default, ImmutableArray<MmcJavaConstraint> platformConstraints = default,
        Version? minimumVersion = null) =>
        SelectFromCandidatesAsync(instance, definition, resolved, preference, Configs.JavaList.Get()?.ToArray() ?? [], token, accountConstraints, platformConstraints, minimumVersion);

    // Only the catalogue read is substitutable for narrow facade checks. All candidate execution,
    // PE inspection, checksums, policy compilation and publication matching remain genuine.
    public static Task<MmcLaunchJavaSelection> SelectFromCandidatesAsync(ModMinecraft.McInstance instance, MmcInstanceDefinition definition,
        MmcResolvedProfile resolved, MmcLaunchJavaPreference preference, IReadOnlyList<Java> catalogue, CancellationToken token,
        ImmutableArray<MmcJavaConstraint> accountConstraints = default, ImmutableArray<MmcJavaConstraint> platformConstraints = default,
        Version? minimumVersion = null) =>
        SelectFromCandidatesCoreAsync(instance, definition, resolved, preference, catalogue, token, null, accountConstraints, platformConstraints, minimumVersion);

    internal static async Task<MmcLaunchJavaSelection> SelectFromCandidatesCoreAsync(ModMinecraft.McInstance instance, MmcInstanceDefinition definition,
        MmcResolvedProfile resolved, MmcLaunchJavaPreference preference, IReadOnlyList<Java> catalogue, CancellationToken token,
        Action<string, MmcCompilationResult>? observeCandidate, ImmutableArray<MmcJavaConstraint> accountConstraints = default,
        ImmutableArray<MmcJavaConstraint> platformConstraints = default, Version? minimumVersion = null) {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(preference);
        if (!Enum.IsDefined(preference.Mode)) throw new MmcLaunchJavaException("MMC_JAVA_PREFERENCE", "Java 选择模式或候选数量无效。");
        try {
            var selected = await MmcJavaRuntimeSelector.SelectAsync(instance.PathVersion, definition, resolved,
                new(preference.Path, preference.Force, preference.VersionRange, preference.InstanceFolderOnly),
                catalogue, token, observeCandidate, accountConstraints, platformConstraints, minimumVersion).ConfigureAwait(false);
            return new(selected.Java, selected.Environment, selected.RuntimeJava) {
                State = selected.RequiresVariantAdoption ? MmcLaunchJavaState.VariantRequired : MmcLaunchJavaState.CurrentView,
                CompiledProfile = selected.CompiledProfile, Diagnostics = selected.Diagnostics
            };
        } catch (MmcJavaRuntimeException error) {
            throw new MmcLaunchJavaException(error.Code, error.Message);
        }
    }
}
