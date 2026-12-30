// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text.Json;
using PCLLF.Agent.Core.Security;
using PCLLF.Agent.Core.Tools;
using PCLLF.Agent.Core.Workspace;

namespace PCLLF.Agent.Tests;

internal static partial class AgentCoreTestSuites
{
    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int LinuxHardLink(string source, string target);
    [DllImport("libc", EntryPoint = "mkfifo", SetLastError = true)]
    private static extern int LinuxMakeFifo(string path, uint mode);
    [DllImport("libc", EntryPoint = "setxattr", SetLastError = true)]
    private static extern int LinuxSetAttribute(string path, string name, byte[] value, nuint length, int flags);
    [DllImport("libc", EntryPoint = "getxattr", SetLastError = true)]
    private static extern nint LinuxGetAttribute(string path, string name, [Out] byte[] value, nuint length);

    private static async Task CheckLinuxWorkspaceAsync(string temporary)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        string root = Directory.CreateDirectory(Path.Combine(temporary, "Case")).FullName;
        string other = Directory.CreateDirectory(Path.Combine(temporary, "case")).FullName;
        var ws = new FakeWorkspaceBridge(root, root, null, null);
        var guard = new AgentWorkspaceGuard(ws.GetWorkspaceSnapshot, Path.Combine(root, "Agent.txt"));
        var allow = new SessionScopedApprovalGate((_, _) => Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce)));
        var tools = new WorkspaceFileTools(guard, ws, allow);
        static void Failure(string result, string message) => Assert.Contains("\"ok\":false", result, message);
        static void Success(string result, string message) => Assert.Contains("\"ok\":true", result, message);

        string upper = Path.Combine(root, "Agent.txt");
        string lower = Path.Combine(root, "agent.txt");
        string different = Path.Combine(other, "agent.txt");
        File.WriteAllText(upper, "self");
        File.WriteAllText(lower, "sibling");
        File.WriteAllText(different, "outside");
        Failure(tools.ReadFile(different), "Case-distinct sibling root");
        Failure(await tools.DeleteFileAsync(upper, "self"), "Running executable protection");
        Success(await tools.WriteFileAsync(lower, "updated", "distinct"), "Case-distinct sibling is writable");
        Assert.Equal("self", File.ReadAllText(upper), "A case-distinct target changed the protected file");
        using (var listing = JsonDocument.Parse(tools.ListDirectory(root)))
            Assert.Equal(2, listing.RootElement.GetProperty("entries").GetArrayLength(), "Listing collapsed case-distinct names");
        using (var glob = JsonDocument.Parse(tools.GlobFiles("*.TXT", root)))
            Assert.Equal(0, glob.RootElement.GetProperty("files").GetArrayLength(), "A Linux glob matched the wrong case");

        string composed = Path.Combine(root, "Café.txt");
        string decomposed = Path.Combine(root, "Cafe\u0301.txt");
        File.WriteAllText(composed, "one");
        File.WriteAllText(decomposed, "two");
        Success(await tools.EditFileAsync(decomposed, "two", "three", "Unicode identity"), "Exact decomposed name");
        Assert.Equal("one", File.ReadAllText(composed), "Unicode normalization aliased an unrelated file");
        Assert.Equal("three", File.ReadAllText(decomposed), "Unicode edit missed its selected target");
        foreach (var entry in new[] { ".local/share/keyrings/login.keyring", ".pki/store", ".password-store/entry" })
        {
            string path = Path.Combine(root, entry);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "hidden");
            Failure(tools.ReadFile(path), "Linux credential-store directory");
            Failure(await tools.WriteFileAsync(path, "ignored", "blocked"), "Cannot update a protected file");
            Assert.Equal("hidden", File.ReadAllText(path), "A protected file changed");
        }
        string sameRootLink = Path.Combine(root, "alias.txt");
        File.CreateSymbolicLink(sameRootLink, lower);
        Failure(tools.ReadFile(sameRootLink), "Even an internal link must be rejected");
        Failure(await tools.DeleteFileAsync(sameRootLink, "blocked"), "An alias must not grant deletion rights");
        Assert.Equal("updated", File.ReadAllText(lower), "An internal alias changed the destination");
        Console.WriteLine("PASS Linux exact path identity, case-sensitive listing and glob, private stores and internal links");

        // A file lock must be observed through the actual inode, not just the path.
        foreach (bool edit in new[] { false, true })
        {
            int prompts = 0;
            var leased = new WorkspaceFileTools(guard, ws, new SessionScopedApprovalGate((request, _) => {
                if (++prompts == 1) return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
                Assert.True(request.ForcePrompt, "File lease conflict did not force a new decision");
                return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.Denied));
            }));
            using (new FileStream(lower, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                Failure(edit ? await leased.EditFileAsync(lower, "updated", "rewrite", "locked") :
                    await leased.WriteFileAsync(lower, "rewrite", "locked"), "A live writer must prevent replacement");
            Assert.Equal(2, prompts, "File lease was silently ignored");
            Assert.Equal("updated", File.ReadAllText(lower), "Open writer lost data");
        }
        foreach (var mode in new[] { UnixFileMode.UserRead, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute })
        {
            File.SetUnixFileMode(lower, mode);
            Failure(await tools.WriteFileAsync(lower, "ignored", "mode"), "Unsafe permission conversion");
            Assert.Equal(mode, File.GetUnixFileMode(lower), "An aborted edit changed mode bits");
            Assert.Equal("updated", File.ReadAllText(lower), "An aborted edit changed content");
        }
        File.SetUnixFileMode(lower, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await CheckLinuxAccessAclAsync(tools, lower);
        Console.WriteLine("PASS Linux advisory leases, read-only and executable files, POSIX ACLs");

        // Move a pinned parent back under a freshly created root. A parent-only check
        // would still see the same inode and file contents at the same absolute path.
        string targetRoot = Directory.CreateDirectory(Path.Combine(temporary, "Root")).FullName;
        string sub = Directory.CreateDirectory(Path.Combine(targetRoot, "parent")).FullName;
        string file = Path.Combine(sub, "config.txt");
        File.WriteAllText(file, "before");
        var owner = new FakeWorkspaceBridge(targetRoot, targetRoot, null, null);
        var ownerGuard = new AgentWorkspaceGuard(owner.GetWorkspaceSnapshot);
        var replacing = new WorkspaceFileTools(ownerGuard, owner, new SessionScopedApprovalGate((_, _) => {
            Directory.Move(targetRoot, targetRoot + ".old");
            Directory.CreateDirectory(targetRoot);
            Directory.Move(Path.Combine(targetRoot + ".old", "parent"), sub);
            return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
        }));
        Failure(await replacing.WriteFileAsync(file, "ignored", "new root"), "Registered root identity changed");
        Assert.Equal("before", File.ReadAllText(file), "A replacement root inherited a pending approval");

        // Unlinking the original may immediately recycle its inode. Keep a descriptor
        // to the observed object across approval rather than trusting a matching hash.
        var reused = new WorkspaceFileTools(ownerGuard, owner, new SessionScopedApprovalGate((_, _) => {
            File.Delete(file);
            File.WriteAllText(file, "before");
            return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
        }));
        Failure(await reused.EditFileAsync(file, "before", "ignored", "replacement"), "Recreated file reused an old approval");
        Assert.Equal("before", File.ReadAllText(file), "A recreated file changed without valid approval");

        int scans = 0;
        owner.SnapshotRequested = () => {
            if (++scans != 2) return;
            Directory.Move(sub, sub + ".moved");
            Directory.CreateDirectory(sub);
            File.WriteAllText(file, "replacement");
        };
        string raced = new WorkspaceFileTools(ownerGuard, owner, allow).ReadFile(file);
        owner.SnapshotRequested = null;
        Failure(raced, "A moved directory must fail the open-handle check");
        Assert.False(raced.Contains("before") || raced.Contains("replacement"), "Failed verification disclosed file data");
        Console.WriteLine("PASS Linux stale root, same-content inode recreation, read-time parent substitution");
    }

    private const string LinuxAccessAcl = "system.posix_acl_access";

    private static byte[] AccessAclMarker()
    {
        // Linux POSIX access ACL xattr, version 2. The named user has no access.
        byte[] entries = new byte[4 + 5 * 8];
        BinaryPrimitives.WriteUInt32LittleEndian(entries, 2);
        void Entry(int index, ushort tag, ushort rights, uint user = uint.MaxValue)
        {
            int offset = 4 + 8 * index;
            BinaryPrimitives.WriteUInt16LittleEndian(entries.AsSpan(offset), tag);
            BinaryPrimitives.WriteUInt16LittleEndian(entries.AsSpan(offset + 2), rights);
            BinaryPrimitives.WriteUInt32LittleEndian(entries.AsSpan(offset + 4), user);
        }
        Entry(0, 1, 6);
        Entry(1, 2, 0, 65534);
        Entry(2, 4, 0);
        Entry(3, 16, 4);
        Entry(4, 32, 0);
        return entries;
    }

    private static async Task CheckLinuxAccessAclAsync(WorkspaceFileTools tools, string path)
    {
        var entries = AccessAclMarker();
        int rc = LinuxSetAttribute(path, LinuxAccessAcl, entries, (nuint)entries.Length, 0);
        Assert.Equal(0, rc, $"Setting a synthetic file ACL failed (errno {Marshal.GetLastPInvokeError()})");
        Assert.Contains("\"ok\":true", await tools.WriteFileAsync(path, "with ACL", "preserve ACL"), "Editing with a POSIX ACL");
        byte[] result = new byte[entries.Length];
        Assert.Equal((nint)entries.Length, LinuxGetAttribute(path, LinuxAccessAcl, result, (nuint)result.Length), "Preserved ACL length");
        Assert.True(entries.SequenceEqual(result), "The replacement lost its access restrictions");
    }
}
