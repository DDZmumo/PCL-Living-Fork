// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.

using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using PCLLF.Agent.Core.Security;
using PCLLF.Agent.Core.Tools;
using PCLLF.Agent.Core.Workspace;

namespace PCLLF.Agent.Tests;

internal static partial class AgentCoreTestSuites
{
    private const string DarwinLib = "/usr/lib/libSystem.B.dylib";
    [DllImport(DarwinLib, EntryPoint = "link", SetLastError = true)]
    private static extern int DarwinHardLink(string source, string target);
    [DllImport(DarwinLib, EntryPoint = "mkfifo", SetLastError = true)]
    private static extern int DarwinMakeFifo(string path, ushort mode);
    [DllImport(DarwinLib, EntryPoint = "setxattr", SetLastError = true)]
    private static extern int SetAttribute(string path, string name, byte[] value, nuint length, uint offset, int options);
    [DllImport(DarwinLib, EntryPoint = "getxattr", SetLastError = true)]
    private static extern nint GetAttribute(string path, string name, [Out] byte[] value, nuint length, uint offset, int options);

    private static int HardLink(string source, string target) => OperatingSystem.IsLinux()
        ? LinuxHardLink(source, target) : DarwinHardLink(source, target);
    private static int MakeFifo(string path, ushort mode) => OperatingSystem.IsLinux()
        ? LinuxMakeFifo(path, mode) : DarwinMakeFifo(path, mode);

    private static void OnPublish(WorkspaceFileTools tools, Action<string> change, bool after = false)
    {
        var property = typeof(WorkspaceFileTools).GetProperty(
            after ? "AfterUnixRenameForTesting" : "BeforeDiskCommitForTesting",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.True(property != null, "Missing disk-commit fixture hook");
        property!.SetValue(tools, change);
    }

    private static async Task RunUnixWorkspaceRegressionsAsync()
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        string system = OperatingSystem.IsLinux() ? "Linux" : "Darwin";
        string temp = CreateTempDirectory(system.ToLowerInvariant());
        try
        {
            string launcher = Directory.CreateDirectory(Path.Combine(temp, "Launcher")).FullName;
            string game = Directory.CreateDirectory(Path.Combine(temp, "Game")).FullName;
            string outside = Directory.CreateDirectory(Path.Combine(temp, "Other")).FullName;
            if (OperatingSystem.IsMacOS())
            {
                foreach (string prefix in new[] { "/var/folders/example", "/tmp/example" })
                {
                    Assert.True(AgentWorkspaceGuard.IsPathWithinRoot("/private" + prefix + "/file", prefix), "Physical file in alias root");
                    Assert.True(AgentWorkspaceGuard.IsPathWithinRoot(prefix + "/file", "/private" + prefix), "Alias file in physical root");
                    Assert.False(AgentWorkspaceGuard.IsPathWithinRoot(prefix + "-other/file", "/private" + prefix), "Alias sibling boundary");
                }
                string canonical = AgentWorkspaceGuard.NormalizeDirectoryPath(game);
                if (canonical.StartsWith("/private/var/", StringComparison.Ordinal) || canonical.StartsWith("/private/tmp/", StringComparison.Ordinal))
                {
                    string alias = canonical["/private".Length..];
                    string instance = Directory.CreateDirectory(Path.Combine(canonical, "versions", "Alias")).FullName;
                    string config = Path.Combine(instance, "config.txt");
                    File.WriteAllText(config, "before");
                    var owner = new FakeWorkspaceBridge(launcher, alias, Path.Combine(alias, "versions", "Alias"), "Alias");
                    var service = new WorkspaceFileTools(new AgentWorkspaceGuard(owner.GetWorkspaceSnapshot), owner,
                        new SessionScopedApprovalGate((_, _) => Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce))));
                    Assert.Contains("\"ok\":true", await service.EditFileAsync(config, "before", "after", "alias owner"), "Alias-owned edit");
                    Assert.Equal(1, owner.RestorePointsCreated.Count, "Physical path must trigger alias root restore point");
                    owner.LockedInstance = "Alias";
                    Assert.Contains("\"ok\":false", await service.DeleteFileAsync(config, "locked alias"), "Physical path must respect alias lock");
                    Assert.Equal("after", File.ReadAllText(config), "Alias owner lock was bypassed");
                    File.Delete(config);
                }
            }
            else await CheckLinuxWorkspaceAsync(temp);
            var ws = new FakeWorkspaceBridge(launcher, game, null, null);
            var guard = new AgentWorkspaceGuard(ws.GetWorkspaceSnapshot);
            int approvals = 0;
            var gate = new SessionScopedApprovalGate((request, _) =>
            {
                approvals++;
                return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
            });
            WorkspaceFileTools Tools() => new(guard, ws, gate);
            var tools = Tools();
            static void Denied(string json, string operation)
            {
                using var result = JsonDocument.Parse(json);
                Assert.True(result.RootElement.TryGetProperty("ok", out var ok) && !ok.GetBoolean(), operation);
                Assert.False(json.Contains("fixture-value", StringComparison.Ordinal), "Denied operation exposed file contents");
            }
            async Task CheckBlocked(string path)
            {
                int initial = approvals;
                Denied(tools.ReadFile(path), "Read must reject untrusted path " + path);
                Denied(tools.GrepFiles("fixture-value", path), "Grep must reject untrusted path");
                Denied(await tools.WriteFileAsync(path, "other", "blocked"), "Write must reject untrusted path");
                Denied(await tools.EditFileAsync(path, "fixture", "other", "blocked"), "Edit must reject untrusted path");
                Denied(await tools.DeleteFileAsync(path, "blocked"), "Delete must reject untrusted path");
                Assert.Equal(initial, approvals, "A path boundary violation must fail before approval");
            }

            string original = Path.Combine(outside, "unrelated.txt");
            File.WriteAllText(original, "fixture-value");
            string hard = Path.Combine(game, "shared-inode.txt");
            string symbolic = Path.Combine(game, "linked.txt");
            string dangling = Path.Combine(game, "missing-link");
            string redirect = Path.Combine(game, "redirect");
            string fifo = Path.Combine(game, "pipe.txt");
            Assert.Equal(0, HardLink(original, hard), "Hard-link fixture");
            Assert.Equal(0, MakeFifo(fifo, 0x180), "FIFO fixture");
            File.CreateSymbolicLink(symbolic, original);
            File.CreateSymbolicLink(dangling, Path.Combine(outside, "missing.txt"));
            Directory.CreateSymbolicLink(redirect, outside);
            foreach (var path in new[] { hard, symbolic, dangling, fifo, Path.Combine(redirect, "unrelated.txt") })
                await CheckBlocked(path);
            Denied(tools.ListDirectory(redirect), "Do not enumerate a linked directory");
            Denied(tools.GlobFiles("*", redirect), "No recursive scans from a symlink");
            string linkedRoot = Path.Combine(temp, "LinkedRoot");
            Directory.CreateSymbolicLink(linkedRoot, outside);
            var linked = new AgentWorkspaceGuard(() => AgentWorkspaceGuard.BuildSnapshot(launcher, null, linkedRoot));
            Assert.False(linked.Resolve(Path.Combine(linkedRoot, "unrelated.txt")).IsInsideWorkspace,
                "Registering a symlink does not grant access to its target");
            Assert.Equal("fixture-value", File.ReadAllText(original), "Links must never affect external content");
            Assert.False(File.Exists(Path.Combine(outside, "missing.txt")), "Dangling link must not create external content");

            foreach (var relative in new[] {
                "Library/Keychains/login.keychain-db", "Library/Preferences/launcher.plist", "backup.keychain-db-wal",
                "AgentHistory.json", "workbench-v1.json", "last-run-v1.json", "PCLLF-settings.json",
                "before-import-sample.json", "org.pcllf.workbench.macos.plist", ".workbench/hidden.txt",
                ".pcllf-agent-foreign/entry"
            })
            {
                string path = Path.Combine(game, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "fixture-value");
                await CheckBlocked(path);
                Assert.Equal("fixture-value", File.ReadAllText(path), "Private data changed");
            }
            string files = tools.GlobFiles("*", game, includeIgnored: true);
            using (var data = JsonDocument.Parse(files))
                Assert.Equal(0, data.RootElement.GetProperty("files").GetArrayLength(), "Glob exposed linked or private files");
            string entries = tools.ListDirectory(game);
            foreach (string hidden in new[] { "shared-inode", "linked.txt", "redirect", "missing-link", "pipe.txt", ".keychain", "AgentHistory", "workbench-v1", ".pcllf-agent-" })
                Assert.False(entries.Contains(hidden, StringComparison.Ordinal), "Directory exposed " + hidden);
            Assert.False(tools.GrepFiles("fixture-value", game).Contains("unrelated.txt"), "Recursive grep followed a link");
            Console.WriteLine($"PASS {system} hard links, symlinks, FIFOs, private launcher data and keychains");

            string nested = Path.Combine(game, "用户的目录", "config", "Café ' ☃.txt");
            Assert.Contains("\"ok\":true", await tools.WriteFileAsync(nested, "alpha", "create private"), "Nested Unicode create");
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(nested), "New files are private");
            const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
            File.SetUnixFileMode(nested, mode);
            byte[] marker = [1, 7, 9, 42];
            string attribute = OperatingSystem.IsLinux() ? "user.org.pcllf.tests.marker" : "org.pcllf.tests.marker";
            int setting = OperatingSystem.IsLinux() ? LinuxSetAttribute(nested, attribute, marker, (nuint)marker.Length, 0)
                : SetAttribute(nested, attribute, marker, (nuint)marker.Length, 0, 0);
            // Some Linux initramfs filesystems expose POSIX ACLs but no user.* namespace.
            // Still require a real extended attribute to round-trip byte for byte on those volumes.
            const int operationNotSupported = 95;
            if (OperatingSystem.IsLinux() && setting != 0 && Marshal.GetLastPInvokeError() == operationNotSupported)
            {
                Console.WriteLine("Linux user.* not supported by this volume, checking a POSIX ACL xattr on the Unicode file");
                marker = AccessAclMarker();
                attribute = LinuxAccessAcl;
                setting = LinuxSetAttribute(nested, attribute, marker, (nuint)marker.Length, 0);
            }
            Assert.Equal(0, setting, $"Set a fixture attribute (errno {Marshal.GetLastPInvokeError()})");
            Assert.Contains("\"ok\":true", await tools.EditFileAsync(nested, "alpha", "beta", "preserve"), "Unicode edit");
            Assert.Equal(mode, File.GetUnixFileMode(nested), "Existing POSIX file mode");
            byte[] read = new byte[marker.Length];
            nint bytes = OperatingSystem.IsLinux() ? LinuxGetAttribute(nested, attribute, read, (nuint)read.Length)
                : GetAttribute(nested, attribute, read, (nuint)read.Length, 0, 0);
            Assert.Equal((nint)marker.Length, bytes, "Attribute size");
            Assert.True(marker.SequenceEqual(read), "Editing lost an extended attribute");
            Assert.Contains("1: beta", tools.ReadFile(nested), "Read the same Unicode name");
            Assert.Contains("\"ok\":true", await tools.DeleteFileAsync(nested, "remove"), "Delete Unicode path");
            Console.WriteLine($"PASS {system} Unicode paths, private creation, POSIX permissions and extended attributes");

            string parent = Directory.CreateDirectory(Path.Combine(game, "approval")).FullName;
            string approved = Path.Combine(parent, "target.txt");
            File.WriteAllText(approved, "before");
            var exchange = new SessionScopedApprovalGate((_, _) =>
            {
                Directory.Move(parent, parent + "-old");
                Directory.CreateDirectory(parent);
                File.WriteAllText(approved, "before");
                return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
            });
            Denied(await new WorkspaceFileTools(guard, ws, exchange).WriteFileAsync(approved, "new", "changed parent"),
                "A replacement parent with identical file contents must be rejected");
            Assert.Equal("before", File.ReadAllText(approved), "Substitute directory must stay intact");
            Assert.Equal("before", File.ReadAllText(Path.Combine(parent + "-old", "target.txt")), "Original directory must stay intact");

            string pending = Path.Combine(game, "pending");
            using (var cancellation = new CancellationTokenSource())
            {
                var interrupted = Tools();
                OnPublish(interrupted, _ => cancellation.Cancel());
                try
                {
                    await interrupted.WriteFileAsync(Path.Combine(pending, "nested", "new.txt"), "payload", "cancel", cancellation.Token);
                    throw new InvalidOperationException("Canceled nested create continued");
                }
                catch (OperationCanceledException ex) when (ex.CancellationToken == cancellation.Token) { }
                Assert.False(Directory.Exists(pending), "Canceled creation must remove new empty directories");
            }

            // Even identical bytes are not proof that a replacement file is
            // the one that was inspected and approved.
            string same = Path.Combine(game, "same.txt");
            File.WriteAllText(same, "before");
            var identical = Tools();
            OnPublish(identical, path =>
            {
                File.Move(path, path + ".previous");
                File.WriteAllText(path, "before");
            });
            Denied(await identical.WriteFileAsync(same, "proposed", "same content"), "Identical replacement inode");
            Assert.Equal("before", File.ReadAllText(same), "Identical replacement must not be overwritten");
            Assert.Equal("before", File.ReadAllText(same + ".previous"), "Displaced original changed");

            foreach (bool useHardLink in new[] { false, true })
            {
                string name = Path.Combine(game, useHardLink ? "late-hard.txt" : "late-symbolic.txt");
                File.WriteAllText(name, "before");
                var linkedFile = Tools();
                OnPublish(linkedFile, path =>
                {
                    File.Move(path, path + ".before");
                    if (useHardLink) Assert.Equal(0, HardLink(original, path), "Late hard link");
                    else File.CreateSymbolicLink(path, original);
                });
                Denied(await linkedFile.EditFileAsync(name, "before", "proposed", "late link"), "Late file redirect");
                Assert.Equal("fixture-value", File.ReadAllText(original), "A late redirect changed external contents");
                Assert.Equal("before", File.ReadAllText(name + ".before"), "A late redirect changed prior contents");
            }

            string privateParent = Directory.CreateDirectory(Path.Combine(game, "private-phase")).FullName;
            string destination = Path.Combine(privateParent, "file.txt");
            File.WriteAllText(destination, "before");
            string substitute = string.Empty;
            var tamper = Tools();
            OnPublish(tamper, _ =>
            {
                var folder = Directory.EnumerateDirectories(privateParent, ".pcllf-agent-*").Single();
                substitute = Path.Combine(folder, "entry");
                File.Move(substitute, substitute + ".other");
                File.WriteAllText(substitute, "external");
            });
            Denied(await tamper.WriteFileAsync(destination, "proposed", "tampered"), "Never publish substituted temporary data");
            Assert.Equal("external", File.ReadAllText(substitute), "Cleanup deleted a foreign temporary file");
            Assert.Equal("before", File.ReadAllText(destination), "Substituted temporary payload was published");
            Console.WriteLine($"PASS {system} interrupted nested create, matching-digest replacement and late file/staging substitutions");

            foreach (var operation in new[] { "create", "replace", "delete" })
            {
                bool create = operation == "create";
                Task<string> Apply(WorkspaceFileTools target, string path, CancellationToken ct = default) =>
                    operation == "delete" ? target.DeleteFileAsync(path, "test", ct) :
                        target.WriteFileAsync(path, "proposed", "test", ct);
                string folder = Directory.CreateDirectory(Path.Combine(game, operation)).FullName;
                string name = operation + ".txt";
                string targetPath = Path.Combine(folder, name);
                if (!create) File.WriteAllText(targetPath, "before");
                string redirectFile = Path.Combine(outside, name);
                File.WriteAllText(redirectFile, "outside");
                var redirecting = Tools();
                OnPublish(redirecting, _ =>
                {
                    Directory.Move(folder, folder + "-moved");
                    Directory.CreateSymbolicLink(folder, outside);
                });
                Denied(await Apply(redirecting, targetPath), "Parent redirect must abort " + operation);
                Assert.Equal("outside", File.ReadAllText(redirectFile), "No publication outside workspace");
                Directory.Delete(folder);
                Directory.Move(folder + "-moved", folder);
                Assert.True(create ? !File.Exists(targetPath) : File.ReadAllText(targetPath) == "before", "Parent race altered target");

                foreach (bool after in new[] { false, true })
                {
                    using var stop = new CancellationTokenSource();
                    var canceling = Tools();
                    OnPublish(canceling, _ => stop.Cancel(), after);
                    try
                    {
                        await Apply(canceling, targetPath, stop.Token);
                        throw new InvalidOperationException("Cancellation was ignored at publication");
                    }
                    catch (OperationCanceledException ex) when (ex.CancellationToken == stop.Token) { }
                    Assert.True(create ? !File.Exists(targetPath) : File.ReadAllText(targetPath) == "before",
                        "Cancellation must preserve original contents for " + operation);
                    Assert.False(Directory.EnumerateFileSystemEntries(folder, ".pcllf-agent-*").Any(), "Orphan staging directory");
                }
                if (create) continue;

                // A third-party save after the actual rename must survive. In
                // that case the prior version is retained in private storage.
                var racing = Tools();
                OnPublish(racing, path =>
                {
                    File.WriteAllText(path + "-other", "latest");
                    File.Move(path + "-other", path, overwrite: true);
                }, after: true);
                string outcome = await Apply(racing, targetPath);
                Denied(outcome, "A second save must prevent an unsafe rollback");
                Assert.Equal("latest", File.ReadAllText(targetPath), "Do not overwrite the newer external save");
                string retained = Path.Combine(Directory.EnumerateDirectories(folder, ".pcllf-agent-*").Single(), "entry");
                Assert.Equal("before", File.ReadAllText(retained), "Displaced contents must be preserved");
                Assert.Contains(retained, outcome, "Return a recovery location");
                Denied(tools.ReadFile(retained), "The tool cannot read retained private data");
            }
            Console.WriteLine($"PASS {system} approval/commit directory swaps, six cancellation boundaries and concurrent recovery");
        }
        finally { TryDeleteDir(temp); }
    }
}
