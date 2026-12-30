// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable

namespace PCLCS;

public sealed record LauncherEnvironmentFacts(string Channel, string? Shell, ulong? InstalledMemoryKiB, uint? Dpi);

/// <summary>
/// The log back end shared by both shells. Split into partial files:
/// <list type="bullet">
/// <item>LogExportBackend.Launcher.cs — the launcher's own logs (ReadLauncherLogs, ExportLauncherLogsAsync, LauncherLogFolder).</item>
/// <item>LogExportBackend.GameRun.cs — the record of the last game run and its logs (ReadLastGameRun,
/// ExportLastGameLogsAsync, GameLogFolder) plus <see cref="GameRunJournal"/>, which the watchers feed.</item>
/// <item>LogExportBackend.Archive.cs — the zip writer and the secret redaction both exports use.</item>
/// </list>
/// </summary>
public sealed partial class LogExportBackend : ILogExportBackend
{
    private readonly Func<LauncherEnvironmentFacts>? environmentFacts;
    public LogExportBackend() { }
    public LogExportBackend(Func<LauncherEnvironmentFacts> readEnvironment) => environmentFacts = readEnvironment;

    public string SuggestFileName(bool game) =>
        $"PCLLF-{(game ? "游戏日志" : "启动器日志")}-{DateTime.Now:yyyyMMdd-HHmmss}.zip";

    public string? GetLogFolder(bool game)
    {
        string? folder = game ? GameLogFolder() : LauncherLogFolder();
        return Directory.Exists(folder) ? folder : null;
    }
}
