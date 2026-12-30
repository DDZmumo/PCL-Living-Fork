// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.Reflection;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLCS.Platform;

namespace PCLLF.Updater.Tests;

/// <summary>Exercise the production update service and managed binary replacement without launching either input.</summary>
internal static class Program {
    private const string Tag = "v99.0.0";
    private const string Name = "PCL-Living-Fork-99.0.0.exe";
    private const string Prefix = "https://cnb.cool/ddzmumo/PCL-Living-Fork/-/releases/download/" + Tag + "/";

    private static int Main(string[] args) {
        if (args.Length != 2) {
            Console.Error.WriteLine("Usage: PCLLF.Updater.Tests <LivingPCL.dll> <PCLLF.Modern.dll>");
            return 2;
        }
        try {
            string host = Input(args[0], "LivingPCL");
            string frontend = Input(args[1], "PCLLF.Modern");
            string hash = Digest(host), frontendHash = Digest(frontend);
            using (var files = new TemporaryInstallation()) {
                var installer = new WindowsUpdateInstaller("PCL Living Fork", (_, _) =>
                    throw new InvalidDataException("This fixture requires managed product assemblies."));
                VerifyIdentity(installer, files, host, hash, frontend, frontendHash);
                VerifyWorkflow(installer, files, host, hash);
            }
            Require(Digest(host) == hash && Digest(frontend) == frontendHash, "Input bytes changed.");
            Console.WriteLine("PASS managed host and frontend identities, rejected targets and hashes, staged update, in-place replacement and cleanup without restart.");
            return 0;
        } catch (Exception error) {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static string Input(string argument, string assemblyName) {
        string path = Path.GetFullPath(argument);
        Require(File.Exists(path) && Path.GetFileName(path).Equals(assemblyName + ".dll", StringComparison.OrdinalIgnoreCase) &&
            AssemblyName.GetAssemblyName(path).Name == assemblyName, $"Expected the actual {assemblyName}.dll.");
        return path;
    }

    private static void VerifyIdentity(WindowsUpdateInstaller installer, TemporaryInstallation files,
        string host, string hash, string frontend, string frontendHash) {
        Require(installer.IsLivingExecutable(host) && !installer.IsLivingExecutable(frontend), "Host and frontend identities were confused.");
        installer.ValidateExecutable(host, hash);
        Reject(() => installer.ValidateExecutable(frontend, frontendHash), "更新文件不是");
        File.Copy(frontend, files.Foreign);
        Reject(() => installer.ReplaceExecutable(host, files.Foreign, hash, Restart: false), "更新目标不是");
        Require(Digest(files.Foreign) == frontendHash, "Rejected target was overwritten.");

        File.Copy(host, files.Target);
        File.AppendAllText(files.Target, "previous-version-overlay");
        File.WriteAllText(files.Config, "preserve-config");
        string before = Digest(files.Target);
        Reject(() => installer.ReplaceExecutable(host, files.Target, new string('0', 64), Restart: false), "SHA256");
        Require(Digest(files.Target) == before && before != hash, "Rejected hash altered the previous version.");
    }

    private static void VerifyWorkflow(WindowsUpdateInstaller installer, TemporaryInstallation files, string host, string hash) {
        var updates = new LauncherSession().Updates;
        using var check = updates.TryBeginCheck() ?? throw new InvalidOperationException("Update already running.");
        var policy = new LauncherDeferredUpdateSession.Policy("managed-fixture", 0, 0);
        var transport = new LocalTransport(files, host, hash);
        var selection = updates.CheckForUpdates(updates.Deferred.Capture(policy), new("1.0.0", "1.0.0"), false,
            new() {
                ReadPolicy = () => policy,
                ReadIgnoredTag = () => "",
                SaveIgnoredTag = _ => { },
                AutomaticCheckEnabled = () => false,
                NoUpdate = _ => throw new InvalidOperationException("Missing update."),
                DeferredChanged = () => { },
                Prompt = (tag, source) => {
                    Require(tag == Tag && source == LauncherUpdateSource.Cnb, "Unexpected offer.");
                    return new(LauncherUpdateChoice.Download, source);
                }
            }, transport) ?? throw new InvalidOperationException("Missing selection.");

        // The adapter replaces just the helper handoff. It can write only the fixture's renamed target.
        var replacement = new ManagedReplacement(files, installer);
        bool shutdownRequested = false;
        updates.DownloadAndUpdate(selection, files.Root, Path.GetFileName(files.Staged), transport, replacement,
            new(() => false, () => false, () => replacement.Reservation = new MemoryStream(),
                () => shutdownRequested = replacement.Reservation is { CanWrite: true }));
        Require(shutdownRequested && replacement.Reservation is { CanWrite: false } && transport.Downloads == 1,
            "Unexpected download count or shutdown reservation lifetime.");
        Require(Digest(files.Target) == hash && Digest(files.Staged) == hash && File.ReadAllText(files.Config) == "preserve-config",
            "Replacement changed the selected bytes, destination name or sidecar configuration.");
    }

    private sealed class ManagedReplacement(TemporaryInstallation files, WindowsUpdateInstaller installer) : ILauncherUpdateInstaller {
        public MemoryStream? Reservation { get; set; }
        public void ValidateExecutable(string staged, string expectedHash) {
            files.CheckStage(staged);
            installer.ValidateExecutable(staged, expectedHash);
        }
        public void BeginReplacement(string staged, string expectedHash) {
            Require(Reservation is { CanWrite: true } && staged == files.Staged, "Unsafe handoff.");
            files.CheckStage(staged);
            installer.ReplaceExecutable(staged, files.Target, expectedHash, Restart: false);
        }
    }

    private sealed class LocalTransport(TemporaryInstallation files, string host, string hash) : ILauncherUpdateTransport {
        public int Downloads { get; private set; }
        public JObject ReadJson(string url, CancellationToken token) {
            Require(url == LauncherUpdateApplicationService.CnbManifestUrl, "Unexpected release request.");
            return new JObject {
                ["tag_name"] = Tag, ["draft"] = false, ["prerelease"] = false,
                ["assets"] = new JArray(
                    new JObject { ["name"] = Name, ["browser_download_url"] = Prefix + Name, ["size"] = new FileInfo(host).Length },
                    new JObject { ["name"] = "SHA256SUMS.txt", ["browser_download_url"] = Prefix + "SHA256SUMS.txt" })
            };
        }
        public JArray ReadReleaseList(string url, CancellationToken token) => throw new IOException("Unexpected catalogue.");
        public string ReadText(string url, CancellationToken token) {
            Require(url == Prefix + "SHA256SUMS.txt", "Unexpected checksum request.");
            return hash + "  " + Name;
        }
        public void Download(LauncherUpdateDownload item, CancellationToken token) {
            files.CheckStage(item.Target);
            Require(++Downloads == 1 && item.Hash == hash && item.Size == new FileInfo(host).Length &&
                item.Url == Prefix + Name && item.Target != files.Staged, "Unexpected download.");
            File.Copy(host, item.Target);
        }
        public void Log(string message) => Console.WriteLine(message);
    }

    private static string Digest(string path) {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
    private static void Reject(Action action, string reason) {
        try { action(); } catch (Exception error) when (error.Message.Contains(reason, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("Unexpectedly accepted an invalid executable or checksum.");
    }
    private static void Require(bool condition, string message) {
        if (!condition) throw new InvalidOperationException(message);
    }
}
