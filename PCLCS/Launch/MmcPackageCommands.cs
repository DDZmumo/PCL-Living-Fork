// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using PCLLF.MMCC.Core;

namespace PCLCS;

// Extracted from the LF WPF launch host. Both hosts review the same redacted
// templates, and settle stage process groups before releasing runtime data.
public sealed record MmcReviewedCommand(string Stage, string RedactedCommand) {
    public override string ToString() => Stage + " [redacted]";
}
public sealed record MmcCommandReview(string Fingerprint, ImmutableArray<MmcReviewedCommand> Entries) {
    public override string ToString() => "MMC command review " + Fingerprint;
}
public static class MmcPackageCommands {
    public static MmcCommandReview? Capture(MmcConfiguration? packageConfiguration, IEnumerable<string>? secrets = null) {
        if (packageConfiguration is null) return null;
        var secretList = secrets?.Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.Ordinal).ToImmutableArray() ?? [];
        var entries = ImmutableArray.CreateBuilder<MmcReviewedCommand>();
        foreach (var stage in new[] { MmcRuntimeCommandStage.PreLoad, MmcRuntimeCommandStage.PreLaunch, MmcRuntimeCommandStage.PostExit }) {
            string? text = MmcRuntimeCommandExecution.Read(packageConfiguration, stage);
            if (text is not null) entries.Add(new(MmcRuntimeCommandExecution.StageName(stage), MmcRuntimeCommandExecution.Redact(text, secretList)));
        }
        string? wrapper = MmcRuntimeWrapperCommand.Read(packageConfiguration);
        if (wrapper is not null) entries.Add(new("WrapperCommand", MmcRuntimeCommandExecution.Redact(wrapper, secretList)));
        if (entries.Count == 0) return null;

        var parts = new List<string> { "PCLLF.MmcPackageCommands/v1" };
        foreach (var entry in entries) { parts.Add(entry.Stage); parts.Add(entry.RedactedCommand); }
        string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Concat(parts.Select(p => p.Length.ToString(CultureInfo.InvariantCulture) + ":" + p)))));
        return new(digest, entries.ToImmutable());
    }

    public static int RunTracked(
        MmcRuntimeCommandStage stage,
        Guid? boundSessionId,
        MmcSessionRuntimeBinding? boundRuntime,
        MmcRuntimeCommandContext context,
        IReadOnlyDictionary<string, string>? variables,
        string command,
        Func<CancellationToken, (IDisposable Guard, MmcAdmissionLease Lease)> acquireAdmission,
        Action<string> log,
        CancellationToken token,
        Action? validateBeforeStart = null) {
        MmcCommandLease cmdLease;
        var begin = acquireAdmission(token);
        using (begin.Guard) {
            validateBeforeStart?.Invoke();
            cmdLease = MmcCommandOperations.Begin(begin.Lease, stage, boundSessionId, boundRuntime);
        }
        MmcRuntimeCommandExecution.MmcRuntimeCommandOutcome outcome = new(TreeProvenExited: false, "包内命令进程组退出尚未确认。", []);
        try {
            ExceptionDispatchInfo? executionFailure = null;
            int exitCode = 0;
            try {
                exitCode = MmcRuntimeCommandExecution.ExecuteTracked(stage, context, variables, command, cmdLease,
                    out outcome, log, token).ExitCode;
            } catch (Exception ex) {
                executionFailure = ExceptionDispatchInfo.Capture(ex);
            }
            try {
                var finish = acquireAdmission(CancellationToken.None);
                using (finish.Guard) {
                    if (outcome.TreeProvenExited) cmdLease.CompleteProvenExited(finish.Lease);
                    else cmdLease.RecordUnconfirmed(finish.Lease, outcome.Diagnostic ?? "包内命令进程组退出尚未确认。", outcome.SurvivingProcesses);
                }
            } catch (Exception settleError) {
                Logger.Warn(settleError, $"MMC 包内命令（{MmcRuntimeCommandExecution.StageName(stage)}）收尾确认失败，保留命令待确认记录");
                if (executionFailure is null) {
                    throw new IOException($"MMC 包内命令（{MmcRuntimeCommandExecution.StageName(stage)}）收尾确认失败，已保留待恢复记录：" + settleError.Message, settleError);
                }
            }
            executionFailure?.Throw();
            return exitCode;
        } finally {
            cmdLease.Dispose();
        }
    }
}

/// <summary>Acquire and dispose on the same worker thread. Never hold across UI or external processes.</summary>
public sealed class MmcQuiescedAdmission : IDisposable {
    private readonly MmcConfigurationQuiescence quiet;
    public MmcAdmissionLease Lease { get; }
    private MmcQuiescedAdmission(MmcConfigurationQuiescence quiet, MmcAdmissionLease lease) =>
        (this.quiet, Lease) = (quiet, lease);
    public void Dispose() {
        try { Lease.Dispose(); } finally { quiet.Dispose(); }
    }

    public static MmcQuiescedAdmission Acquire(string instanceRoot, Guid instanceId, CancellationToken token) {
        var quiet = MmcConfigurationCoordinator.Quiesce(instanceRoot, token);
        try {
            return new(quiet, MmcAdmissionGate.Acquire(instanceRoot, instanceId, TimeSpan.Zero, token));
        } catch {
            quiet.Dispose();
            throw;
        }
    }
}
