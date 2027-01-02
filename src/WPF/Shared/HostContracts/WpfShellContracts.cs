// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.Windows;
using System.Windows.Threading;
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Wpf.Shared;

/// <summary>Only the composition root sees the registered modules. Resources and controls belong to their own factories.</summary>
public interface IWpfShellFactory {
    ShellKind Kind { get; }
    void Bind(WpfShellHost host);
    Application CreateApplication();
    ShellKind? ChooseInitialShell();
    void SavePreference(ShellKind kind);
    bool RecordOpening(ShellKind kind, ShellKind? previous);
    ResourceDictionary LoadResources();
    Task PrepareAsync(CancellationToken token);
    IWpfShell Create(ShellSnapshot? previous);
    void Notify(string message, bool error);
    void PresentLog(MeloongCore.LogBehavior behavior, string brief, string detail, bool firstCrash);
}

public interface IWpfShell : IAsyncDisposable {
    Window Window { get; }
    ShellKind Kind { get; }
    ShellSnapshot Capture();
    void Restore(ShellSnapshot state);
    bool IsReady { get; }
    bool IsPageMounted { get; }
    string? SwitchBlockReason();
    void SetActive(bool active);
    void PrepareEnter();
    Task AnimateAsync(bool entering);
    void ResetAnimation();
    void RefreshStyle();
    void Commit(bool introduction);
    bool HandleException(DispatcherUnhandledExceptionEventArgs args);
    void EndSession(bool confirm);
    ShellMusicSnapshot? CaptureAudio();
    void RestoreAudio(ShellMusicSnapshot audio);
}
