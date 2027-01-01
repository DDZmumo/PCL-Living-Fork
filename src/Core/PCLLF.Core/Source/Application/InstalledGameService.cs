// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// Local JVM execution, using the LF catalog, libraries and instance rules.
// Token-by-token expansion adapted from 58ee3737 macOS/Core/Launch.cs.
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;

namespace PCLCS.Applications;

public sealed record InstalledGameOptions(string Instance, string Player, string? JavaPath = null,
    int MemoryMiB = 2048, int Width = 854, int Height = 480, string? Server = null, string? World = null,
    DependencyAction Decision = DependencyAction.NeedsInput) {
    public bool UseInstanceMemory { get; init; }
    public bool UseInstanceWindow { get; init; }
}

public sealed record LaunchSummary(string Instance, string MainClass, Version Java, int LibraryCount,
    int MemoryMiB, bool Started, bool Ready, int? ProcessId = null, int? ExitCode = null) {
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ManagedGamePlan? Managed { get; init; }
}

public sealed partial class InstalledGameService(LauncherSession session, LauncherWorkspace workspace) {
    private static string PlatformName => OperatingSystem.IsMacOS() ? "osx" :
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux" : throw new PlatformNotSupportedException();

    private static void ValidateOptions(InstalledGameOptions options) {
        if (options.MemoryMiB is < 128 or > 1048576 || options.Width is < 100 or > 32768 || options.Height is < 100 or > 32768 ||
            options.Server != null && options.World != null) throw new ArgumentException("启动选项无效。");
    }

    public async Task<LaunchSummary> LaunchAsync(InstalledGameOptions options, bool planOnly, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        ValidateOptions(options);
        string version = workspace.Resolve("versions", options.Instance);
        if (version.Contains(Path.PathSeparator)) throw new InvalidDataException("版本路径包含类路径分隔符。");
        var versionBinding = DirectoryBinding.Capture(version);
        InstanceCatalogService.CheckLaunchMetadata(workspace, version);
        var inspection = MmcInstanceInspector.Read(version);
        versionBinding.Validate();
        if (!inspection.Management.CanUseLegacyBackend)
            return await LaunchManagedCoreAsync(session, new(workspace, null, null), options, inspection, planOnly, token).ConfigureAwait(false);

        // A Java probe may run an external process. Reserve both roots before probing,
        // and never adopt a replacement directory just because its spelling is unchanged.
        var target = new LaunchLocation(version, InstanceCatalogService.ResolveWorkspaceGameDirectory(workspace, version));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        token = cancellation.Token;
        var lifetime = session.TryBeginLaunch(target) ?? throw new IOException("实例正在使用。");
        try {
            lifetime.ArmCancellation(cancellation.Cancel);
            var backups = new WorkspaceBackups(session, workspace, options.Instance);
            void ValidateTarget() {
                token.ThrowIfCancellationRequested();
                versionBinding.Validate();
                workspace.Resolve("versions", options.Instance, ".pclignore");
                VerifyOrdinaryInstance(version, token);
                if (backups.HasPendingRecovery(target, token))
                    throw new IOException("存在未完成的存档恢复，请先处理后再启动。");
            }
            ValidateTarget();
            var candidates = await JavaCatalog.ReadAsync(options.JavaPath is null ? null : [options.JavaPath], token).ConfigureAwait(false);
            ValidateTarget();
            var preference = new JavaPreference(options.JavaPath == null ? 0 : 3, options.JavaPath);
            var initial = JavaCatalog.Select(candidates, preference, 0) ?? throw new FileNotFoundException("未找到可用的 Java。");
            var profile = Profile(initial);
            var java = JavaCatalog.SelectForInstance(candidates, preference, profile.Version, profile.Metadata, profile.JarVersion)
                ?? throw new InvalidOperationException("Java 版本不符合要求。");
            if (java != initial) profile = Profile(java);
            InstalledProfile Profile(JavaInstallation selected) => InstanceCatalogService.Open(workspace, options.Instance,
                RulesFor(selected).Matches, PlatformName, selected.Architecture == "x86", token);
            string entry = (string?)profile.Metadata["mainClass"] ?? throw new InvalidDataException("缺少游戏入口。");
            if (!Regex.IsMatch(entry, @"\A[\w$]+(?:\.[\w$]+)*\z")) throw new InvalidDataException("游戏入口无效。");
            var player = OfflineLoginPolicy.Authorize(options.Player, profile.Version.Vanilla, false);
            var request = new LaunchRequest(target, workspace.Root, new(AccountProvider.Offline, player.Uuid), preference,
                java.Architecture == "x86" ? Math.Min(Java.X86MaxHeapMiB, options.MemoryMiB) : options.MemoryMiB,
                new(options.Width, options.Height), [], options.Server, options.World);
            request.Validate(new(version, profile.GamePath));
            lifetime.Capture(request);
            CheckDependencies(profile, java, options.Decision, token);
            foreach (var file in profile.Libraries) await Verify(file, token).ConfigureAwait(false);
            var summary = new LaunchSummary(options.Instance, entry, java.Version, profile.Libraries.Count,
                request.MemoryMiB, false, false);
            string natives = workspace.Resolve(".pcl-natives-" + Guid.NewGuid().ToString("N"));
            var start = Build(profile, java, request, player, entry, natives, out var bridge);
            ValidateTarget();
            if (planOnly) return summary;
            Directory.CreateDirectory(natives);
            var binding = DirectoryBinding.Capture(natives);
            try {
                await ExtractNatives(natives, profile.Libraries, token).ConfigureAwait(false);
                if (bridge != null) {
                    binding.Validate();
                    using var stream = new FileStream(Path.Combine(natives, BridgeName), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    stream.Write(bridge);
                }
                LegacyFreeTypeSecurityPatch.VerifyBeforeLaunch(
                    profile.Libraries.Where(f => f.RequiredSecuritySha256 != null).ToArray(), natives);
                request.Validate(target);
                if (request.QuickPlayWorld is { } world) VerifyWorld(target.Game, world);
                binding.Validate();
                ValidateTarget();
                var result = await GameProcessRunner.RunAsync(lifetime, start, token).ConfigureAwait(false);
                return summary with { Started = true, Ready = result.Ready, ProcessId = result.ProcessId, ExitCode = result.ExitCode };
            } finally {
                if (!lifetime.PreserveNativeDirectory) {
                    binding.Validate();
                    Directory.Delete(natives, true);
                }
            }
        } finally { lifetime.EndLaunch(); }
    }

    /// <summary>Read-only admission check shared by hosts that already hold the launch reservation.</summary>
    public static void VerifyOrdinaryInstance(string version, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        MmcInstanceCapabilities.RequireLegacy(version, "普通启动");
        if (MmcInstancePaths.Attributes(Path.Combine(version, ".pclignore")) != null)
            throw new IOException("版本尚未安装完成。");
        // Only expose Pending's path callback. The desktop reader skips oversized
        // journals, which cannot prove that a headless launch is safe to proceed.
        var reader = new PackUpdateEngine<MmcPackageUpdateFile, MmcPackageUpdatePackage, MmcPackageUpdateChange,
            MmcPackageUpdatePlan, object>(new() {
            EnsureWithin = (root, path) => {
                token.ThrowIfCancellationRequested();
                MmcInstancePackageUpdatePlanning<object>.Within(root, path);
                if (MmcInstancePaths.Attributes(path) is not { } attributes) return;
                bool directory = (attributes & FileAttributes.Directory) != 0;
                if (Path.GetFileName(path) == "transaction.json" ? directory || new FileInfo(path).Length > 16 * 1024 * 1024 : !directory)
                    throw new IOException("无法确认整合包事务记录，请先检查原实例。");
            }
        });
        if (reader.Pending(version).Count != 0)
            throw new IOException("存在未完成的文件事务，请先恢复原实例。");
    }

    private void CheckDependencies(InstalledProfile profile, JavaInstallation java, DependencyAction choice, CancellationToken token) =>
        CheckDependencies(profile.GamePath, profile.Version, java.Version, choice, token, workspace.Check);

    private static void CheckDependencies(string gamePath, McVersion version, Version java, DependencyAction choice,
        CancellationToken token, Action<string> check) {
        string mods = Path.Combine(gamePath, "mods");
        check(mods);
        if (!Directory.Exists(mods) || version.ModLoaderVersions.Count == 0) return;
        var loader = version.ModLoaderVersions.First();
        var report = DependencyReview.Inspect(mods, loader.Key.ToString().ToLowerInvariant(), loader.Value,
            version.VanillaName, java.ToString(), token);
        if (!report.NeedsDecision || choice == DependencyAction.Continue) return;
        if (choice == DependencyAction.Cancel) throw new OperationCanceledException();
        throw new DependencyInputRequiredException();
    }

    private async Task Verify(LegacyMinecraftLibrary file, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        workspace.Check(file.LocalPath);
        await VerifyFileAsync(file.LocalPath, file.Size > 0 ? file.Size : null, file.SHA1, token).ConfigureAwait(false);
    }

    /// <summary>Check a manifest entry after the host has validated the file's location.</summary>
    public static async Task VerifyFileAsync(string path, long? size, string? sha1, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        await using var input = File.OpenRead(path);
        if (size.HasValue && input.Length != size.Value) throw new InvalidDataException("支持库大小不符。");
        if (!string.IsNullOrEmpty(sha1) && !string.Equals(
            Convert.ToHexString(await SHA1.HashDataAsync(input, token).ConfigureAwait(false)), sha1, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("游戏文件校验失败。");
    }

    public static async Task ExtractNatives(string path, IEnumerable<LegacyMinecraftLibrary> libraries, CancellationToken token) {
        long remaining = 512L << 20;
        foreach (var library in libraries.Where(item => item.IsNatives)) {
            using var archive = ZipFile.OpenRead(library.LocalPath);
            foreach (var entry in archive.Entries) {
                token.ThrowIfCancellationRequested();
                if (Path.GetExtension(entry.Name).ToLowerInvariant() is not (".dll" or ".so" or ".dylib" or ".jnilib")) continue;
                if (entry.Name != Path.GetFileName(entry.Name) || entry.Name.Contains('\\') || entry.Name.Contains(':') ||
                    entry.Length > 256 * 1024 * 1024 || (remaining -= entry.Length) < 0)
                    throw new InvalidDataException("原生库条目无效。");
                using var source = entry.Open();
                await using var output = new FileStream(Path.Combine(path, entry.Name), FileMode.CreateNew, FileAccess.Write);
                await source.CopyToAsync(output, token).ConfigureAwait(false);
            }
        }
    }

    public static void VerifyNativeOverrides(IEnumerable<LegacyMinecraftLibrary> libraries, string natives) =>
        LegacyFreeTypeSecurityPatch.VerifyBeforeLaunch(
            libraries.Where(f => f.RequiredSecuritySha256 != null).ToArray(), natives);
}
