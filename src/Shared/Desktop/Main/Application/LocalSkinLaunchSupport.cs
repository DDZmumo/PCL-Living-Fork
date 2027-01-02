// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Security.Cryptography;
using PCLCS.Applications;
using PCLLF.MMCC.Core;

namespace PCL;

internal static class LocalSkinLaunchSupport {
    internal const string AgentFileName = "authlib-injector.jar";
    // Unmodified upstream 1.2.8 build 56. The launcher, not a mutable cache pointer, pins these bytes.
    internal const string AgentSha256 = "9c7f4343e6c82034958ffb48c14a2cb0c85928be7283103ce17da00c6d5a7b10";
    private static readonly SemaphoreSlim CacheGate = new(1, 1);

    internal static LocalSkinLaunch? Capture(string player, string uuid) {
        if (LauncherApplicationServices.SkinLibrary.Store.ReadOfflineTextures(player) is not { } textures) return null;
        if (!Guid.TryParse(uuid, out var profile)) throw new IOException("离线角色标识无效，无法应用本地皮肤库。");
        return new(player, profile, textures);
    }

    internal static LocalSkinServiceProcess? PrepareNative(ILegacyLaunchLoginResult login, Java java, ProcessStartInfo start, CancellationToken token) {
        if (login.Type != "Legacy" || Capture(login.Name, login.Uuid) is not { } appearance) return null;
        if (java.Version.Major < 8) throw new IOException("应用离线皮肤库需要 Java 8 或更高版本。");
        string agentPath = EnsureAgentAsync(Path.Combine(ModBase.PathPure.Value, "LocalSkinAgent"), token).GetAwaiter().GetResult();
        var session = Start(appearance, token);
        string metadata = Convert.ToBase64String(Encoding.UTF8.GetBytes(session.Endpoint.Metadata));
        start.Arguments = $"\"-javaagent:{PathUtils.ToShortPath(agentPath)}={session.Endpoint.Address}\" " +
            "-Dauthlibinjector.side=client -Dauthlibinjector.noLogFile=true " +
            $"-Dauthlibinjector.yggdrasil.prefetched={metadata} " + start.Arguments;
        return session;
    }

    internal static LocalSkinServiceProcess Start(LocalSkinLaunch appearance, CancellationToken token) =>
        LocalSkinServiceProcess.StartAsync(Environment.ProcessPath ?? throw new IOException("无法定位启动器程序。"), appearance, token).GetAwaiter().GetResult();

    internal static byte[] BundledBytes(CancellationToken token) {
        token.ThrowIfCancellationRequested();
        using var input = typeof(LocalYggdrasilServer).Assembly.GetManifestResourceStream(@"Launch\authlib-injector.jar")
            ?? throw new IOException("启动器缺少内置离线皮肤组件，请重新安装启动器。");
        if (input.Length is < 1 or > MmcRuntimeAuthenticationSupport.MaximumAgentBytes)
            throw new InvalidDataException("内置离线皮肤组件大小异常。");
        byte[] bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != AgentSha256)
            throw new InvalidDataException("内置离线皮肤组件校验失败，请重新安装启动器。");
        return bytes;
    }

    internal static async Task<string> EnsureAgentAsync(string root, CancellationToken token) {
        await CacheGate.WaitAsync(token).ConfigureAwait(false);
        try {
            string path = Path.Combine(root, AgentSha256, AgentFileName);
            if (await VerifiedAsync(root, path, token).ConfigureAwait(false)) return path;
            var bytes = BundledBytes(token);
            CheckCachePath(root, path);
            token.ThrowIfCancellationRequested();
            try {
                LocalGameDataStore.AtomicWrite(path, bytes, null, false);
            } catch (IOException) {
                // Another launcher can finish publishing the same immutable file first.
                if (await VerifiedAsync(root, path, token).ConfigureAwait(false)) return path;
                throw;
            }
            if (!await VerifiedAsync(root, path, token).ConfigureAwait(false))
                throw new IOException("离线皮肤组件写入后校验失败。");
            return path;
        } finally { CacheGate.Release(); }
    }

    private static async Task<bool> VerifiedAsync(string root, string path, CancellationToken token) {
        CheckCachePath(root, path);
        if (!File.Exists(path)) return false;
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length is < 1 or > MmcRuntimeAuthenticationSupport.MaximumAgentBytes) return false;
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(input, token).ConfigureAwait(false)) == AgentSha256;
    }

    private static void CheckCachePath(string root, string path) {
        for (string current = path; current.Length >= root.Length; current = Path.GetDirectoryName(current)!) {
            try {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new IOException("本地皮肤代理缓存包含链接。");
            } catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
}
