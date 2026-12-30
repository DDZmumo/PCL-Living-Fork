// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS.Applications;

public enum InstallationOperation { Install, Modify, Update, Recover, ImportFolder, AddFolder, Save, Mod }
public enum InstallationState { Succeeded, Failed, Canceled }

/// <summary>Completed business work. No native loader, window, live provider or shell-specific model is retained.</summary>
public sealed record InstallationReport(InstallationOperation Operation, string Name, string Path, InstallationState State) {
    public string? PreviousPath { get; init; }
    public string? GameRoot { get; init; }
    public string? Backup { get; init; }
    public string? Failure { get; init; }
    public ModFileInstallResult? InstalledMod { get; init; }
    public bool RenameFailed { get; init; }
    public bool SelectionRefreshed { get; internal init; }
    public long Revision { get; internal init; }
}

public sealed partial class LauncherSession {
    private readonly Queue<InstallationReport> reports = new();
    private InstallationReport? latestInstallation;
    public InstallationReport? LastInstallation => Volatile.Read(ref latestInstallation);
    public event Action? InstallationCompleted;

    public void RecordInstalledMod(ModFileInstallResult installed) =>
        CompleteInstallation(new(InstallationOperation.Mod, Path.GetFileName(installed.Destination),
            installed.Destination, InstallationState.Succeeded) { InstalledMod = installed });

    internal void CompleteInstallation(InstallationReport report, LauncherInstance? replacement = null) {
        if (report.Failure is { } diagnostic)
            report = report with { Failure = new LogExportBackend.LineSanitizer().Clean(diagnostic) };
        if (report.State == InstallationState.Succeeded && report.PreviousPath != null && replacement != null &&
            LauncherSelection.SamePath(replacement.Path, report.Path))
            report = report with { SelectionRefreshed = Selection.TryRefresh(report.PreviousPath, replacement) };
        lock (shellGate) {
            report = report with { Revision = (latestInstallation?.Revision ?? 0) + 1 };
            reports.Enqueue(report);
            Volatile.Write(ref latestInstallation, report);
        }
        if (InstallationCompleted is not { } observers) return;
        foreach (Action observer in observers.GetInvocationList()) {
            try { observer(); }
            catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Installation observer: {0}", error.GetType().Name); }
        }
    }

    // The source and replacement may both be mounted. A failed transition
    // returns its entire unconsumed queue to the previous shell.
    public InstallationReport? TakeInstallation(ShellKind shell) {
        lock (shellGate) {
            if (transition != null || shell != activeShell) return null;
            return reports.TryDequeue(out var report) ? report : null;
        }
    }
}
