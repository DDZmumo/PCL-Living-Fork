// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;
using PCLLF.MMCC.Core;

namespace PCLLF.Desktop.Backend;

public static partial class ManagedInstances
{
    public static async Task ImportAsync(string archive, string root, string name,
        IReadOnlyList<JavaRuntime> localJava, int workers, IProgress<Transfer> progress, CancellationToken token,
        MmcImportRecoveryEntry? retry = null)
    {
        var target = Downloads.NewTarget(root, name);
        MmcInstancePaths.EnsureNoLinks(target);
        var owner = DirectoryBinding.Capture(root);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var import = PackGuard.TrackWriter(PackFeature.Import, linked.Cancel);
        using var create = PackGuard.TrackWriter(PackFeature.Create, linked.Cancel);
        token = linked.Token;
        void Validate()
        {
            owner.Validate();
            PackGuard.ThrowIfLocked(PackFeature.Create);
            PackGuard.ThrowIfLocked(PackFeature.Import);
        }
        Validate();
        progress.Report(Transfer.Phase("核对 MMC / Prism 整合包"));
        using var source = await MmcArchiveSourceReader.ReadAsync(archive, cancellationToken: token).ConfigureAwait(false);
        if (retry != null)
        {
            owner.Validate(retry.MinecraftRoot);
            if (!retry.CanRetry || source.PackageSha256 != retry.PackageSha256)
                throw new IOException("原始整合包或游戏目录不一致，不能重试。");
        }
        var metadata = Downloads.ManagedMetadata(root);
        progress.Report(Transfer.Phase("解析 MMC 组件及平台规则"));
        var resolved = await MmcMetadataResolution.ResolveAsync(source.Package, metadata, cancellationToken: token).ConfigureAwait(false);
        if (!resolved.Resolution.IsComplete || resolved.Resolution.Profile is not { } profile)
            throw new InvalidDataException("无法解析 MMC 组件。" + string.Join("；", resolved.Resolution.Diagnostics
                .Where(d => d.Severity == MmcDiagnosticSeverity.Error).Take(3).Select(d => d.Message)));
        var environment = await EnvironmentForImport(profile, localJava, token).ConfigureAwait(false);
        Validate();
        _ = Downloads.NewTarget(root, name);
        var backend = new MmcInstanceBackend<Fetch>(metadata, Caches(root), Downloads.ManagedArtifact,
            (files, ct) => Downloads.Batch(files, workers, progress, ct, "校验和下载 MMC 运行文件"));
        progress.Report(Transfer.Phase($"安装 MMC 实例 · {environment.OperatingSystem} · Java {environment.JavaMajor}"));
        var request = new MmcInstanceImportRequest(archive, target, name, environment)
        {
            TransactionCheckpoint = (stage, _) =>
            {
                if (stage is MmcTransactionCheckpoint.BeforeMutation or MmcTransactionCheckpoint.BeforeDecision)
                    Validate();
            }
        };
        var result = retry == null
            ? await backend.ImportPreparedAutomaticallyAsync(source, request, token, preparedResolution: resolved).ConfigureAwait(false)
            : await backend.RetryInitialImportAsync(retry, request, token).ConfigureAwait(false);
        RequireSuccess(result.Status, result.Failure, token);
    }

    internal static async Task<MmcRuntimeEnvironment> EnvironmentForImport(MmcResolvedProfile profile,
        IReadOnlyList<JavaRuntime> localJava, CancellationToken token)
    {
        var target = DesktopTarget.Current;
        var platform = new MmcRuntimeEnvironment(target.MinecraftOS, target.JavaArch == "aarch64" ? "arm64" : "x86_64", 0);
        var provisional = MmcProfileCompiler.Compile(profile, platform);
        if (provisional.HasErrors || provisional.Profile == null)
            throw new InvalidDataException("此平台无法解析整合包的启动配置。" + string.Join("；",
                provisional.Diagnostics.Where(d => d.Severity == MmcDiagnosticSeverity.Error).Take(3).Select(d => d.Message)));
        var policy = provisional.Profile.JavaPolicy;
        if (policy.Kind == MmcJavaPolicyKind.Unsatisfiable) throw new InvalidDataException("组件声明的 Java 要求相互冲突。");
        // Never consult JavaPath or execute a program supplied by the archive.
        foreach (var candidate in localJava)
        {
            token.ThrowIfCancellationRequested();
            if (candidate.ProbedVersion == null || !candidate.Supports(candidate.Major) || !policy.Allows(candidate.Major)) continue;
            MmcRuntimeJavaSnapshot runtime;
            try { runtime = await MmcJavaRuntimeSelector.ProbeComponentAsync(candidate.Path, token).ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or MmcJavaRuntimeException or
                TimeoutException or System.ComponentModel.Win32Exception) { continue; }
            if (runtime.Major != candidate.Major || !target.MatchesArchitecture(runtime.Architecture)) continue;
            var compiled = MmcProfileCompiler.Compile(profile, platform with { JavaMajor = runtime.Major });
            if (!compiled.HasErrors && compiled.Profile?.JavaPolicy.Allows(runtime.Major) == true)
                return compiled.Profile.Environment;
        }
        string required = policy.Kind == MmcJavaPolicyKind.DeclaredCandidates ? string.Join("、", policy.AllowedMajors) : "兼容版本";
        throw new IOException($"未找到适合此 MMC 实例的 Java（{required}，{target.JavaArch}）。请先在 Java 设置中下载或导入，再重新安装。");
    }
}
