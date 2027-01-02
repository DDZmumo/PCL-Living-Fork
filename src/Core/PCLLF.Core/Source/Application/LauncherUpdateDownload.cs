// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// Same-version, pinned-hash fallback and task admission moved from LF ModLauncherUpdate.
using PCLCS.Platform;

namespace PCLCS.Applications;

public sealed record LauncherUpdateInstallActions(Func<bool> DeletionActive, Func<bool> DownloadsActive,
    Func<IDisposable?> ReserveShutdown, Action Shutdown);

public sealed partial class LauncherUpdateApplicationService {
    private static readonly Regex Checksum = new(@"\A([0-9a-fA-F]{64})\s+\*?(.+?)\s*\z", RegexOptions.NonBacktracking);

    public static string ManifestHash(string manifest, string name) {
        string? found = null;
        foreach (string line in manifest.Replace("\r", "").Split('\n')) {
            var match = Checksum.Match(line);
            if (!match.Success || match.Groups[2].Value != name) continue;
            string hash = match.Groups[1].Value.ToLowerInvariant();
            if (found is not null && found != hash) throw new InvalidDataException("发布附件存在冲突的 SHA256 校验值。");
            found = hash;
        }
        return found ?? throw new InvalidDataException("发布附件缺少对应的 SHA256 校验值。");
    }

    public JObject ReleaseForDownloadSource(JObject info, LauncherUpdateSource source,
        ILauncherUpdateTransport transport, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        var confirmed = ValidateReleaseInfo(info, LauncherUpdateChannel.StableAndPrerelease);
        if (source == confirmed.Source) return (JObject)info.DeepClone();
        JObject selected;
        if (source == LauncherUpdateSource.GitHub) {
            selected = (JObject)transport.ReadJson(GitHubApi + "/tags/" + Uri.EscapeDataString(confirmed.Tag), token).DeepClone();
            token.ThrowIfCancellationRequested();
        } else if (source == LauncherUpdateSource.Cnb) {
            selected = (JObject)info.DeepClone();
            foreach (var asset in ((JArray)selected["assets"]!).OfType<JObject>()) {
                string? name = asset["name"]?.ToString();
                if (!ValidFilename(name)) throw new InvalidDataException("备用附件名称无效。");
                asset["browser_download_url"] = DownloadPrefix(source, confirmed.Tag) + Uri.EscapeDataString(name!);
            }
        } else throw new ArgumentOutOfRangeException(nameof(source));
        var candidate = ValidateReleaseInfo(selected, LauncherUpdateChannel.StableAndPrerelease, source);
        if (candidate.Tag != confirmed.Tag) throw new InvalidDataException("所选源的发布版本与已确认版本不一致。");
        if (candidate.Size != confirmed.Size) throw new InvalidDataException("所选源的附件大小与已确认版本不一致。");
        return selected;
    }

    public string DownloadUpdate(JObject info, string staged, ILauncherUpdateTransport transport,
        ILauncherUpdateInstaller installer, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        var release = (JObject)info.DeepClone();
        var candidate = ValidateReleaseInfo(release, LauncherUpdateChannel.StableAndPrerelease);
        var directory = DirectoryBinding.Capture(Path.GetDirectoryName(Path.GetFullPath(staged))!);
        void CheckTarget() {
            token.ThrowIfCancellationRequested();
            directory.Validate();
            MmcInstancePaths.EnsureNoLinks(staged);
        }
        string ReadHash(Candidate selected) {
            token.ThrowIfCancellationRequested();
            string manifest = transport.ReadText(selected.ManifestUrl, token);
            token.ThrowIfCancellationRequested();
            return ManifestHash(manifest, selected.Name);
        }
        void Download(Candidate selected, string hash) {
            CheckTarget();
            transport.Download(new(selected.ExecutableUrl, staged, hash, selected.Size), token);
            CheckTarget();
            if (new FileInfo(staged).Length != selected.Size) throw new InvalidDataException("更新附件大小无效。");
            installer.ValidateExecutable(staged, hash);
            CheckTarget();
        }

        string? expectedHash = null;
        try {
            expectedHash = ReadHash(candidate);
            Download(candidate, expectedHash);
            return expectedHash;
        } catch (Exception error) {
            error.ThrowIfCanceled();
            CheckTarget();
            transport.Log((candidate.Source == LauncherUpdateSource.Cnb ? "CNB" : "GitHub") + " 下载未完成，尝试备用源的同版本附件。");
        }
        var fallback = ReleaseForDownloadSource(release, Alternate(candidate.Source), transport, token);
        var other = ValidateReleaseInfo(fallback, LauncherUpdateChannel.StableAndPrerelease);
        string fallbackHash = ReadHash(other);
        if (expectedHash is not null && expectedHash != fallbackHash)
            throw new InvalidDataException("CNB 与 GitHub 的更新校验值不一致，已停止更新。");
        Download(other, fallbackHash);
        return fallbackHash;
    }

    /// <summary>Only publish a checked candidate after a shutdown reservation. Do not cancel after helper launch.</summary>
    public void DownloadAndUpdate(LauncherUpdateSelection selection, string basePath, string executableName,
        ILauncherUpdateTransport transport, ILauncherUpdateInstaller installer, LauncherUpdateInstallActions actions,
        CancellationToken token = default) {
        const string busy = "版本删除尚未完成，请稍后再更新启动器。";
        token.ThrowIfCancellationRequested();
        if (actions.DeletionActive()) throw new InvalidOperationException(busy);
        if (!ValidFilename(executableName) || !executableName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新目标无效。");
        var release = (JObject)selection.Release.DeepClone();
        ValidateReleaseInfo(release, selection.Channel);
        string folder = LauncherRuntimePaths.UpdateFolder(Path.GetFullPath(basePath));
        MmcInstancePaths.EnsureNoLinks(folder);
        Directory.CreateDirectory(folder);
        var binding = DirectoryBinding.Capture(folder);
        string staged = Path.Combine(folder, executableName);
        string partial = Path.Combine(folder, "pcl-fork-" + Guid.NewGuid().ToString("N") + ".exe");
        bool published = false;
        try {
            var selected = ReleaseForDownloadSource(release, selection.Source, transport, token);
            binding.Validate();
            string hash = DownloadUpdate(selected, partial, transport, installer, token);
            // Transfers can survive a shell switch. Only the final publication, helper and exit
            // need a stable owner. Recheck the live task and deletion guards after that handoff.
            using var replacement = session.EnterUpdateInteraction(replacing: true, token);
            if (actions.DownloadsActive()) throw new InvalidOperationException("仍有下载任务正在进行。请等待任务结束后重试更新。");
            using var reservation = actions.ReserveShutdown() ?? throw new InvalidOperationException(busy);
            token.ThrowIfCancellationRequested();
            binding.Validate();
            MmcInstancePaths.EnsureNoLinks(partial);
            MmcInstancePaths.EnsureNoLinks(staged);
            File.Move(partial, staged, true);
            published = true;
            binding.Validate();
            // The Windows adapter verifies the final path and hash again immediately before starting it.
            installer.BeginReplacement(staged, hash);
            actions.Shutdown();
        } finally {
            if (!published) {
                try {
                    binding.Validate();
                    MmcInstancePaths.EnsureNoLinks(partial);
                    File.Delete(partial);
                } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                    transport.Log("无法清理本次更新的临时文件。");
                }
            }
        }
    }
}
