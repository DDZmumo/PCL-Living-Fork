// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Agent.Core.Mcp;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Agent.Core.Security;
using PCLLF.Agent.Core.Settings;
using PCLLF.Agent.Core.Tools;
using PCLLF.Agent.Core.Web;
using PCLLF.Agent.Core.Workspace;

namespace PCLLF.Agent.Tests;

internal static partial class AgentCoreTestSuites
{
    public static async Task CheckApprovalModesAsync()
    {
        var gate = new SessionScopedApprovalGate((_, _) => Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.Denied)));
        async Task<bool> Allowed(string tool, AgentApprovalTier tier) =>
            (await gate.RequestApprovalAsync(new AgentApprovalRequest(tool, tier, "fixture"))).IsApproved;
        Assert.False(await Allowed("web_search", AgentApprovalTier.Network), "Default should ask before searching");
        Assert.False(await Allowed("settings_patch", AgentApprovalTier.L1ScopedWrite), "Default should ask before writing");
        gate.Mode = AgentApprovalMode.Assisted;
        Assert.True(await Allowed("web_fetch", AgentApprovalTier.Network), "Assisted should permit web queries");
        Assert.True(await Allowed("settings_patch", AgentApprovalTier.L1ScopedWrite), "Assisted should permit ordinary settings");
        Assert.False(await Allowed("fs_write", AgentApprovalTier.L1ScopedWrite), "Assisted should still ask before file writes");
        Assert.False(await Allowed("settings_patch", AgentApprovalTier.L2HighRisk), "High-risk settings still need approval");
        gate.Mode = AgentApprovalMode.Full;
        Assert.True(await Allowed("shell_exec", AgentApprovalTier.L2HighRisk), "Explicit full access should allow enabled tools");
        Assert.False((await gate.RequestApprovalAsync(new AgentApprovalRequest("fs_edit", AgentApprovalTier.L1ScopedWrite, "forced", ForcePrompt: true))).IsApproved,
            "ForcePrompt must bypass AgentApprovalMode.Full");
        var sessionGate = new SessionScopedApprovalGate((_, _) => Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedForSession)));
        Assert.True((await sessionGate.RequestApprovalAsync(new AgentApprovalRequest("fs_edit", AgentApprovalTier.L1ScopedWrite, "grant-session", ScopeKey: "fs:edit"))).IsApproved,
            "Session grant should succeed");
        int forceInvocations = 0;
        var forceCheckGate = new SessionScopedApprovalGate((req, _) =>
        {
            forceInvocations++;
            return Task.FromResult(req.ForcePrompt
                ? new AgentApprovalDecision(AgentApprovalOutcome.Denied, "forced")
                : new AgentApprovalDecision(AgentApprovalOutcome.ApprovedForSession));
        });
        Assert.True((await forceCheckGate.RequestApprovalAsync(new AgentApprovalRequest("fs_edit", AgentApprovalTier.L1ScopedWrite, "grant-session", ScopeKey: "fs:edit"))).IsApproved,
            "Initial session grant should succeed");
        Assert.False((await forceCheckGate.RequestApprovalAsync(new AgentApprovalRequest("fs_edit", AgentApprovalTier.L1ScopedWrite, "forced-reconfirm", ScopeKey: "fs:edit", ForcePrompt: true))).IsApproved,
            "ForcePrompt must bypass cached session scope");
        Assert.Equal(2, forceInvocations, "ForcePrompt must invoke approval handler again");
        gate.Mode = AgentApprovalMode.Ask;
        Assert.False(await Allowed("shell_exec", AgentApprovalTier.L2HighRisk), "Reverting the mode retained access");
    }

    public static Task RunWorkspaceGuardTestsAsync()
    {
        string tempRoot = CreateTempDirectory("ws-guard");
        try
        {
            string pclDir = Path.Combine(tempRoot, "PCL");
            string gameDirA = Path.Combine(tempRoot, "MC");
            string siblingOutside = Path.Combine(tempRoot, "MC_other");
            string selfExe = Path.Combine(pclDir, "PCL-Living-Fork.exe");
            Directory.CreateDirectory(pclDir);
            Directory.CreateDirectory(gameDirA);
            Directory.CreateDirectory(siblingOutside);
            File.WriteAllText(selfExe, "stub");

            string rawLaunchFolders = $"Main>{gameDirA}|Pack>$\\.minecraft";
            AgentWorkspaceSnapshot snap = AgentWorkspaceGuard.BuildSnapshot(
                launcherBaseDirectory: pclDir,
                rawLaunchFoldersRegistry: rawLaunchFolders,
                rawSelectedFolder: gameDirA,
                activeInstanceDirectory: Path.Combine(gameDirA, "versions", "Fabric-1.21.1"),
                activeInstanceName: "Fabric-1.21.1");

            var guard = new AgentWorkspaceGuard(() => snap, protectedSelfBinaryPath: selfExe);

            // Registered roots include PCL, Main game folder, and expanded $.minecraft
            Assert.True(snap.Roots.Count == 3, $"Expected 3 roots, got {snap.Roots.Count}");

            // Valid path inside registered game folder
            WorkspacePathResolution inside = guard.Resolve(Path.Combine(gameDirA, "versions", "Fabric-1.21.1", "config", "sodium.json"));
            Assert.True(inside.IsInsideWorkspace, "Path inside registered game folder must be allowed.");
            Assert.False(inside.IsProtectedSelfBinary, "Config file is not self binary.");

            // Sibling prefix attack: tempRoot\MC_other must NOT match tempRoot\MC
            WorkspacePathResolution prefixAttack = guard.Resolve(Path.Combine(siblingOutside, "secret.txt"));
            Assert.False(prefixAttack.IsInsideWorkspace, "Sibling directory prefix attack must be rejected.");

            // Traversal attack: ..\..\MC_other\secret.txt must be rejected
            WorkspacePathResolution traversal = guard.Resolve(Path.Combine(gameDirA, "..", "MC_other", "secret.txt"));
            Assert.False(traversal.IsInsideWorkspace, "Path traversal outside roots must be rejected.");

            // Self-executable protection inside PCL base dir
            WorkspacePathResolution selfRes = guard.Resolve(selfExe);
            Assert.True(selfRes.IsInsideWorkspace, "Self exe is inside PCL base dir.");
            Assert.True(selfRes.IsProtectedSelfBinary, "Self exe must be marked protected.");

            // Ignored large Minecraft dirs
            Assert.True(AgentWorkspaceGuard.IsIgnoredSearchDirectory(Path.Combine(gameDirA, "assets")), "assets must be ignored by default.");
            Assert.True(AgentWorkspaceGuard.IsIgnoredSearchDirectory(Path.Combine(gameDirA, "libraries")), "libraries must be ignored by default.");
            Assert.False(AgentWorkspaceGuard.IsIgnoredSearchDirectory(Path.Combine(gameDirA, "config")), "config must not be ignored.");
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }

        return Task.CompletedTask;
    }

    public static async Task RunWorkspaceFileToolsTestsAsync()
    {
        string tempRoot = CreateTempDirectory("ws-files");
        try
        {
            string pclDir = Path.Combine(tempRoot, "PCL");
            string gameDir = Path.Combine(tempRoot, "Game");
            string instDir = Path.Combine(gameDir, "versions", "Pack1");
            string configDir = Path.Combine(instDir, "config");
            string assetsDir = Path.Combine(gameDir, "assets");
            Directory.CreateDirectory(pclDir);
            Directory.CreateDirectory(configDir);
            Directory.CreateDirectory(assetsDir);

            string cfgFile = Path.Combine(configDir, "sodium-options.json");
            await File.WriteAllTextAsync(cfgFile, "{\n  \"quality\": \"fancy\",\n  \"maxFps\": 120\n}\n");
            await File.WriteAllTextAsync(Path.Combine(assetsDir, "ignored.json"), "{}");

            var fakeWorkspace = new FakeWorkspaceBridge(pclDir, gameDir, instDir, "Pack1");
            var guard = new AgentWorkspaceGuard(fakeWorkspace.GetWorkspaceSnapshot, Path.Combine(pclDir, "LivingPCL.exe"));
            var approvedGate = new SessionScopedApprovalGate((req, _) => Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce)));
            var tools = new WorkspaceFileTools(guard, fakeWorkspace, approvedGate);

            // Cancel after the tool starts, during workspace resolution, before it enters the scan.
            using (var stop = new CancellationTokenSource()) {
                fakeWorkspace.SnapshotRequested = stop.Cancel;
                try {
                    tools.GrepFiles("not-found", gameDir, cancellationToken: stop.Token);
                    throw new InvalidOperationException("Search ignored cancellation after starting.");
                } catch (OperationCanceledException ex) when (ex.CancellationToken == stop.Token) { }
                finally { fakeWorkspace.SnapshotRequested = null; }
            }
            using (var listing = JsonDocument.Parse(tools.ListDirectory(gameDir, maxEntries: 1))) {
                Assert.True(listing.RootElement.GetProperty("truncated").GetBoolean() &&
                    listing.RootElement.GetProperty("totalEntries").GetInt32() == 2 &&
                    listing.RootElement.GetProperty("entries")[0].GetProperty("name").GetString() == "assets",
                    "Bounded directory listing lost its total or alphabetical first item.");
            }

            // fs_glob skips assets/ by default
            string globJson = tools.GlobFiles("*.json", gameDir);
            Assert.Contains("sodium-options.json", globJson, "Glob should find config json");
            Assert.False(globJson.Contains("ignored.json", StringComparison.Ordinal), "Glob should skip assets/");

            // fs_read returns 1-based line numbers
            string readJson = tools.ReadFile(cfgFile, 1, 10);
            using JsonDocument readDoc = JsonDocument.Parse(readJson);
            string readContent = readDoc.RootElement.GetProperty("content").GetString() ?? "";
            Assert.Contains("2:   \"quality\": \"fancy\"", readContent, "ReadFile should include line numbers");

            foreach (var name in new[] { ".env.local", "launcher_accounts.json", "Setup.ini", "agent-config.json", "chat-history.json", "private.pem" })
            {
                var sensitive = Path.Combine(configDir, name);
                File.WriteAllText(sensitive, "fixturePrivateValue");
                Assert.Contains("\"ok\":false", tools.ReadFile(sensitive), "Sensitive files are not available to fs_read");
                Assert.Contains("\"ok\":false", tools.GrepFiles("fixturePrivateValue", sensitive), "Direct grep must reject private files");
                Assert.Contains("\"ok\":false", await tools.WriteFileAsync(sensitive, "overwritten", "test"), "Protect credential files on write");
                Assert.False(tools.GlobFiles("*", gameDir, includeIgnored: true).Contains(name), "Glob must not list private files");
                Assert.False(tools.ListDirectory(configDir).Contains(name), "Directory must not list private files");
            }
            using var grep = JsonDocument.Parse(tools.GrepFiles("fixturePrivateValue", gameDir));
            Assert.Equal(0, grep.RootElement.GetProperty("matches").GetArrayLength(), "Recursive grep leaked a private file");
            string log = Path.Combine(configDir, "sample.log");
            File.WriteAllText(log, "Authorization: Bearer test-secret-123\nAPI_KEY=other-secret-456\npassword:\n  folded-value\n");
            Assert.False(tools.ReadFile(log).Contains("test-secret-123"), "Authorization must be masked");
            Assert.False(tools.ReadFile(log, 4).Contains("folded-value"), "Offset must not skip redaction context");
            Assert.False(tools.GrepFiles("API_KEY", log).Contains("other-secret-456"), "Grep must sanitize before returning lines");

            // fs_edit updates file and triggers EnvironmentHistory restore point
            string editJson = await tools.EditFileAsync(cfgFile, "\"quality\": \"fancy\"", "\"quality\": \"fast\"", "Lower quality for FPS");
            Assert.Contains("\"ok\":true", editJson, "EditFile should succeed");
            Assert.Equal(1, fakeWorkspace.RestorePointsCreated.Count, "Edit inside instance must trigger restore point");
            string newText = await File.ReadAllTextAsync(cfgFile);
            Assert.Contains("\"quality\": \"fast\"", newText, "File content must be updated");

            // Locked instance blocks writes
            fakeWorkspace.LockedInstance = "Pack1";
            string lockedJson = await tools.EditFileAsync(cfgFile, "\"maxFps\": 120", "\"maxFps\": 60", "Locked write");
            Assert.Contains("\"ok\":false", lockedJson, "Write to locked instance must fail");
            Assert.Contains("locked", lockedJson, "Error must mention lock");
            fakeWorkspace.LockedInstance = null;

            // #118: Concurrent edit during approval must re-prompt on latest content and preserve concurrent edit
            string tomlFile = Path.Combine(configDir, "test.toml");
            await File.WriteAllTextAsync(tomlFile, "quality=fancy\nmaxFps=120\n");
            int editPrompts = 0;
            var conflictGate = new SessionScopedApprovalGate(async (req, _) =>
            {
                editPrompts++;
                if (editPrompts == 1)
                {
                    await File.WriteAllTextAsync(tomlFile, "quality=fancy\nmaxFps=144\n");
                    return new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce);
                }

                Assert.True(req.ForcePrompt, "Concurrent edit conflict must force explicit re-prompt");
                Assert.Contains("maxFps=144", req.Detail ?? "", "Concurrent edit conflict re-prompt must display latest disk context instead of stale preview");
                Assert.False((req.Detail ?? "").Contains("maxFps=120", StringComparison.Ordinal), "Conflict re-prompt must not show stale maxFps=120 context");
                return new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce);
            });
            var conflictTools = new WorkspaceFileTools(guard, fakeWorkspace, conflictGate);
            string mergedJson = await conflictTools.EditFileAsync(tomlFile, "quality=fancy", "quality=fast", "Lower quality");
            Assert.Contains("\"ok\":true", mergedJson, "Re-confirmed concurrent edit should succeed");
            Assert.Equal(2, editPrompts, "Concurrent edit must trigger second explicit confirmation");
            string mergedText = await File.ReadAllTextAsync(tomlFile);
            Assert.Contains("quality=fast", mergedText, "Approved edit should be applied");
            Assert.Contains("maxFps=144", mergedText, "Concurrent user save must not be overwritten by stale snapshot");

            // #118: Declining re-confirmation leaves disk untouched; instance lock acquired during approval aborts write
            await File.WriteAllTextAsync(tomlFile, "quality=fancy\nmaxFps=120\n");
            int denyPrompts = 0;
            var denyConflictGate = new SessionScopedApprovalGate(async (req, _) =>
            {
                denyPrompts++;
                if (denyPrompts == 1)
                {
                    await File.WriteAllTextAsync(tomlFile, "quality=fancy\nmaxFps=165\n");
                    return new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce);
                }
                return new AgentApprovalDecision(AgentApprovalOutcome.Denied, "User canceled conflict");
            });
            var denyConflictTools = new WorkspaceFileTools(guard, fakeWorkspace, denyConflictGate);
            string deniedConflictJson = await denyConflictTools.EditFileAsync(tomlFile, "quality=fancy", "quality=fast", "Lower quality");
            Assert.Contains("\"ok\":false", deniedConflictJson, "Declined conflict re-confirmation must abort");
            Assert.Equal("quality=fancy\nmaxFps=165\n", await File.ReadAllTextAsync(tomlFile), "Disk content must remain intact when conflict re-prompt is denied");

            // #118: Instance lock acquired while awaiting WriteFile approval must block write
            string writeTarget = Path.Combine(configDir, "late-lock.txt");
            await File.WriteAllTextAsync(writeTarget, "before");
            var lateLockGate = new SessionScopedApprovalGate((_, _) =>
            {
                fakeWorkspace.LockedInstance = "Pack1";
                return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
            });
            var lateLockTools = new WorkspaceFileTools(guard, fakeWorkspace, lateLockGate);
            string lateLockWrite = await lateLockTools.WriteFileAsync(writeTarget, "after", "Late lock test");
            Assert.Contains("\"ok\":false", lateLockWrite, "Lock acquired during approval must abort WriteFile");
            Assert.Equal("before", await File.ReadAllTextAsync(writeTarget), "File must not be overwritten after late lock");
            fakeWorkspace.LockedInstance = null;

            // #118: Concurrent write during WriteFileAsync & DeleteFileAsync approval triggers ForcePrompt and preserves disk when denied
            await File.WriteAllTextAsync(writeTarget, "v1");
            int writeConflictPrompts = 0;
            var writeConflictGate = new SessionScopedApprovalGate(async (req, _) =>
            {
                writeConflictPrompts++;
                if (writeConflictPrompts == 1)
                {
                    await File.WriteAllTextAsync(writeTarget, "concurrent-user-v2");
                    return new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce);
                }
                Assert.True(req.ForcePrompt, "Concurrent modification during WriteFile must force re-confirmation");
                Assert.Contains("文件内容在等待确认期间已被外部修改", req.Detail ?? "", "WriteFile conflict re-prompt must explain concurrent modification");
                Assert.Contains(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("concurrent-user-v2")))[..12],
                    req.Detail ?? "", "WriteFile conflict re-prompt must include latest disk digest");
                return new AgentApprovalDecision(AgentApprovalOutcome.Denied, "User kept concurrent write");
            });
            var writeConflictTools = new WorkspaceFileTools(guard, fakeWorkspace, writeConflictGate);
            Assert.Contains("\"ok\":false", await writeConflictTools.WriteFileAsync(writeTarget, "agent-v3", "Write conflict"), "Denied WriteFile conflict must abort");
            Assert.Equal("concurrent-user-v2", await File.ReadAllTextAsync(writeTarget), "WriteFile conflict denial must preserve concurrent content");
            Assert.Equal(2, writeConflictPrompts, "WriteFile conflict must prompt twice");

            int deleteConflictPrompts = 0;
            var deleteConflictGate = new SessionScopedApprovalGate(async (req, _) =>
            {
                deleteConflictPrompts++;
                if (deleteConflictPrompts == 1)
                {
                    await File.WriteAllTextAsync(writeTarget, "concurrent-user-v3");
                    return new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce);
                }
                Assert.True(req.ForcePrompt, "Concurrent modification during DeleteFile must force re-confirmation");
                Assert.Contains(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("concurrent-user-v3")))[..12],
                    req.Detail ?? "", "DeleteFile conflict re-prompt must include the latest disk digest");
                Assert.Contains("外部修改", req.Detail ?? "", "DeleteFile conflict re-prompt must report concurrent modification");
                return new AgentApprovalDecision(AgentApprovalOutcome.Denied, "User kept file");
            });
            var deleteConflictTools = new WorkspaceFileTools(guard, fakeWorkspace, deleteConflictGate);
            Assert.Contains("\"ok\":false", await deleteConflictTools.DeleteFileAsync(writeTarget, "Delete conflict"), "Denied DeleteFile conflict must abort");
            Assert.Equal("concurrent-user-v3", await File.ReadAllTextAsync(writeTarget), "DeleteFile conflict denial must preserve file");
            Assert.Equal(2, deleteConflictPrompts, "DeleteFile conflict must prompt twice");

            foreach (System.Text.Encoding encoding in new System.Text.Encoding[] {
                new System.Text.UnicodeEncoding(false, true), new System.Text.UnicodeEncoding(true, true),
                new System.Text.UTF32Encoding(false, true), new System.Text.UTF32Encoding(true, true)
            })
            {
                string encodedFile = Path.Combine(configDir, "options-" + encoding.CodePage + ".txt");
                await File.WriteAllTextAsync(encodedFile, "lang=中文\nquality=fancy\n", encoding);
                string edit = await tools.EditFileAsync(encodedFile, "quality=fancy", "quality=fast", "Preserve text encoding");
                Assert.Contains("\"ok\":true", edit, "Editing " + encoding.WebName + " failed");
                byte[] expectedBytes = encoding.GetPreamble().Concat(encoding.GetBytes("lang=中文\nquality=fast\n")).ToArray();
                Assert.True(expectedBytes.SequenceEqual(await File.ReadAllBytesAsync(encodedFile)), "Preserve BOM and bytes for " + encoding.WebName);
            }

            // #119: Restore-point creation failure inside instance must block fs_edit, fs_write, fs_delete unless explicitly overridden
            fakeWorkspace.FailRestorePoint = true;
            await File.WriteAllTextAsync(tomlFile, "quality=fancy\nmaxFps=120\n");
            int rpFailPrompts = 0;
            var rpDenyGate = new SessionScopedApprovalGate((req, _) =>
            {
                rpFailPrompts++;
                if (req.ForcePrompt) return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.Denied, "No restore point"));
                return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
            });
            var rpDenyTools = new WorkspaceFileTools(guard, fakeWorkspace, rpDenyGate);
            Assert.Contains("\"ok\":false", await rpDenyTools.EditFileAsync(tomlFile, "quality=fancy", "quality=fast", "Test RP fail"), "Edit must fail when instance restore point fails and override is denied");
            Assert.Equal("quality=fancy\nmaxFps=120\n", await File.ReadAllTextAsync(tomlFile), "Original file must remain unchanged after RP failure");
            Assert.Contains("\"ok\":false", await rpDenyTools.WriteFileAsync(tomlFile, "overwritten", "Test RP fail write"), "Write must fail when instance restore point fails and override is denied");
            Assert.Equal("quality=fancy\nmaxFps=120\n", await File.ReadAllTextAsync(tomlFile), "Original file must remain unchanged after write RP failure");
            Assert.Contains("\"ok\":false", await rpDenyTools.DeleteFileAsync(tomlFile, "Test RP fail delete"), "Delete must fail when instance restore point fails and override is denied");
            Assert.True(File.Exists(tomlFile), "Original file must not be deleted after delete RP failure");
            Assert.True(rpFailPrompts >= 6, "Each operation must prompt explicitly when restore point fails");

            // #119: Explicit override allows continuing without restore point (even in Full mode, ForcePrompt still fires)
            int rpOverridePrompts = 0;
            var rpOverrideGate = new SessionScopedApprovalGate((req, _) =>
            {
                rpOverridePrompts++;
                return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
            })
            {
                Mode = AgentApprovalMode.Full
            };
            var rpOverrideTools = new WorkspaceFileTools(guard, fakeWorkspace, rpOverrideGate);
            string overrideRes = await rpOverrideTools.EditFileAsync(tomlFile, "quality=fancy", "quality=fast", "Override RP fail");
            Assert.Contains("\"ok\":true", overrideRes, "Explicit override on RP failure must allow edit");
            Assert.Contains("\"restorePointId\":null", overrideRes, "Overridden edit must report restorePointId=null");
            Assert.Equal(1, rpOverridePrompts, "ForcePrompt must still prompt once under Full mode when RP fails");
            Assert.Contains("quality=fast", await File.ReadAllTextAsync(tomlFile), "Overridden edit must update file");

            // #119: Cancellation during restore-point creation propagates OperationCanceledException without override prompt
            fakeWorkspace.CancelRestorePoint = true;
            int cancelPrompts = 0;
            var cancelRpGate = new SessionScopedApprovalGate((req, _) =>
            {
                if (req.ForcePrompt) cancelPrompts++;
                return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
            });
            var cancelRpTools = new WorkspaceFileTools(guard, fakeWorkspace, cancelRpGate);
            bool canceled = false;
            try
            {
                await cancelRpTools.EditFileAsync(tomlFile, "quality=fast", "quality=fancy", "Cancel RP");
            }
            catch (OperationCanceledException)
            {
                canceled = true;
            }
            finally
            {
                fakeWorkspace.CancelRestorePoint = false;
            }
            Assert.True(canceled, "Canceled restore point must propagate OperationCanceledException");
            Assert.Equal(0, cancelPrompts, "Canceled restore point must not trigger override prompt");

            // #119: Non-instance file proceeds normally without RP warning
            string nonInstanceFile = Path.Combine(pclDir, "note.txt");
            await File.WriteAllTextAsync(nonInstanceFile, "alpha");
            int nonInstPrompts = 0;
            var nonInstGate = new SessionScopedApprovalGate((req, _) =>
            {
                nonInstPrompts++;
                Assert.False(req.ForcePrompt, "Non-instance file must not trigger restore-point failure prompt");
                return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
            });
            var nonInstTools = new WorkspaceFileTools(guard, fakeWorkspace, nonInstGate);
            Assert.Contains("\"ok\":true", await nonInstTools.EditFileAsync(nonInstanceFile, "alpha", "beta", "Non-instance edit"), "Non-instance edit should succeed without RP");
            Assert.Equal(1, nonInstPrompts, "Non-instance edit should only prompt once");
            fakeWorkspace.FailRestorePoint = false;

            // Default ILauncherWorkspaceBridge fail-closed write lock & inactive-instance restore-point fallback
            string inactiveInstDir = Path.Combine(gameDir, "versions", "Pack2");
            string inactiveConfigDir = Path.Combine(inactiveInstDir, "config");
            Directory.CreateDirectory(inactiveConfigDir);
            string inactiveFile = Path.Combine(inactiveConfigDir, "inactive.toml");
            await File.WriteAllTextAsync(inactiveFile, "enabled=true\n");

            ILauncherWorkspaceBridge legacyBridge = new LegacyWorkspaceBridge(pclDir, gameDir, instDir, "Pack1");
            Assert.False(legacyBridge.TryAcquireInstanceWriteLock(cfgFile, "legacy active", out IDisposable? legacyActiveLease, out string? legacyActiveLocked),
                "Default TryAcquireInstanceWriteLock must fail closed for active instance");
            Assert.True(legacyActiveLease is null && legacyActiveLocked == "Pack1", "Default lock denial should report active instance name with null lease");
            Assert.False(legacyBridge.TryAcquireInstanceWriteLock(inactiveFile, "legacy inactive", out IDisposable? legacyInactiveLease, out string? legacyInactiveLocked),
                "Default TryAcquireInstanceWriteLock must fail closed for inactive instance");
            Assert.True(legacyInactiveLease is null && legacyInactiveLocked == "Pack2", "Default lock denial should report inactive instance name");
            Assert.False(legacyBridge.TryAcquireInstanceWriteLock(Path.Combine(gameDir, "options.txt"), "legacy game root", out IDisposable? legacySharedLease, out string? legacySharedLocked),
                "Default TryAcquireInstanceWriteLock must fail closed inside registered game root");
            Assert.True(legacySharedLease is null && !string.IsNullOrWhiteSpace(legacySharedLocked), "Default lock denial should report game root ownership");
            Assert.True(legacyBridge.TryAcquireInstanceWriteLock(nonInstanceFile, "legacy non-instance", out IDisposable? legacyNonInstLease, out string? legacyNonInstLocked),
                "Default TryAcquireInstanceWriteLock should still allow non-instance launcher files");
            Assert.True(legacyNonInstLease is null && legacyNonInstLocked is null, "Non-instance lock should succeed without lease");

            LauncherRestorePointOutcome inactiveRpOutcome = await legacyBridge.EnsureRestorePointDetailedAsync(inactiveFile, "inactive edit");
            Assert.Equal(LauncherRestorePointStatus.Failed, inactiveRpOutcome.Status, "Inactive instance edit must not silently return NotApplicable when legacy RP returns null");
            Assert.Equal("Pack2", inactiveRpOutcome.InstanceName, "Inactive instance failure should report owning instance name");
            LauncherRestorePointOutcome nonInstRpOutcome = await legacyBridge.EnsureRestorePointDetailedAsync(nonInstanceFile, "non-instance edit");
            Assert.Equal(LauncherRestorePointStatus.NotApplicable, nonInstRpOutcome.Status, "Non-instance file should still report NotApplicable");

            int inactivePrompts = 0;
            var inactiveGate = new SessionScopedApprovalGate((req, _) =>
            {
                inactivePrompts++;
                return Task.FromResult(req.ForcePrompt
                    ? new AgentApprovalDecision(AgentApprovalOutcome.Denied, "No restore point for inactive instance")
                    : new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
            });
            var inactiveTools = new WorkspaceFileTools(guard, fakeWorkspace, inactiveGate);
            Assert.Contains("\"ok\":false", await inactiveTools.EditFileAsync(inactiveFile, "enabled=true", "enabled=false", "Inactive edit"),
                "Inactive instance without restore point must require ForcePrompt and block when denied");
            Assert.Equal("enabled=true\n", await File.ReadAllTextAsync(inactiveFile), "Inactive instance file must remain unchanged when RP override is denied");
            Assert.Equal(2, inactivePrompts, "Inactive instance edit without RP must trigger explicit ForcePrompt");

            // Post-check / pre-commit concurrent modification detection & safe rollback on fs_edit, fs_write, fs_delete
            static void SetBeforeCommitHook(WorkspaceFileTools target, Action<string>? hook)
            {
                var prop = typeof(WorkspaceFileTools).GetProperty(
                    "BeforeDiskCommitForTesting",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Assert.True(prop is not null, "BeforeDiskCommitForTesting hook should exist");
                prop!.SetValue(target, hook);
            }

            string raceEditFile = Path.Combine(configDir, "race-edit.toml");
            await File.WriteAllTextAsync(raceEditFile, "quality=fancy\nmaxFps=120\n");
            int raceEditPrompts = 0;
            int raceEditHookHits = 0;
            var raceEditDenyGate = new SessionScopedApprovalGate((req, _) =>
            {
                raceEditPrompts++;
                if (raceEditPrompts == 1) return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
                Assert.True(req.ForcePrompt, "Late concurrent modification before File.Replace must trigger ForcePrompt");
                return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.Denied, "Keep external save B"));
            });
            var raceEditDenyTools = new WorkspaceFileTools(guard, fakeWorkspace, raceEditDenyGate);
            SetBeforeCommitHook(raceEditDenyTools, target =>
            {
                if (raceEditHookHits++ == 0) File.WriteAllText(target, "quality=fancy\nmaxFps=240\n");
            });
            Assert.Contains("\"ok\":false", await raceEditDenyTools.EditFileAsync(raceEditFile, "quality=fancy", "quality=fast", "Late race edit deny"),
                "Denied late concurrent edit must abort");
            Assert.Equal(2, raceEditPrompts, "Late concurrent edit must re-prompt user");
            Assert.Equal("quality=fancy\nmaxFps=240\n", await File.ReadAllTextAsync(raceEditFile),
                "External save B written right before File.Replace must be restored intact");

            int raceEditApprovePrompts = 0;
            int raceEditApproveHookHits = 0;
            await File.WriteAllTextAsync(raceEditFile, "quality=fancy\nmaxFps=120\n");
            var raceEditApproveGate = new SessionScopedApprovalGate((req, _) =>
            {
                raceEditApprovePrompts++;
                if (raceEditApprovePrompts == 2) Assert.True(req.ForcePrompt, "Late race reconfirmation must set ForcePrompt");
                return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
            });
            var raceEditApproveTools = new WorkspaceFileTools(guard, fakeWorkspace, raceEditApproveGate);
            SetBeforeCommitHook(raceEditApproveTools, target =>
            {
                if (raceEditApproveHookHits++ == 0) File.WriteAllText(target, "quality=fancy\nmaxFps=240\n");
            });
            Assert.Contains("\"ok\":true", await raceEditApproveTools.EditFileAsync(raceEditFile, "quality=fancy", "quality=fast", "Late race edit merge"),
                "Approved late concurrent edit should succeed on merged latest content");
            Assert.Equal(2, raceEditApprovePrompts, "Late concurrent edit merge must prompt twice");
            string raceMerged = await File.ReadAllTextAsync(raceEditFile);
            Assert.True(raceMerged.Contains("quality=fast", StringComparison.Ordinal) && raceMerged.Contains("maxFps=240", StringComparison.Ordinal),
                "Merged late concurrent edit must preserve external save B alongside applied edit");

            string raceWriteFile = Path.Combine(configDir, "race-write.toml");
            await File.WriteAllTextAsync(raceWriteFile, "v1");
            int raceWritePrompts = 0;
            int raceWriteHookHits = 0;
            var raceWriteGate = new SessionScopedApprovalGate((req, _) =>
            {
                raceWritePrompts++;
                if (raceWritePrompts == 1) return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
                Assert.True(req.ForcePrompt, "Late concurrent write overwrite must trigger ForcePrompt");
                return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.Denied, "Keep external save"));
            });
            var raceWriteTools = new WorkspaceFileTools(guard, fakeWorkspace, raceWriteGate);
            SetBeforeCommitHook(raceWriteTools, target =>
            {
                if (raceWriteHookHits++ == 0) File.WriteAllText(target, "external-write-B");
            });
            Assert.Contains("\"ok\":false", await raceWriteTools.WriteFileAsync(raceWriteFile, "agent-overwrite", "Late race write"),
                "Denied late concurrent write must abort");
            Assert.Equal(2, raceWritePrompts, "Late concurrent write must prompt twice");
            Assert.Equal("external-write-B", await File.ReadAllTextAsync(raceWriteFile),
                "External save B written right before WriteFile File.Replace must be restored intact");

            string raceCreateFile = Path.Combine(configDir, "race-create.toml");
            int raceCreatePrompts = 0;
            int raceCreateHookHits = 0;
            var raceCreateGate = new SessionScopedApprovalGate((req, _) =>
            {
                raceCreatePrompts++;
                if (raceCreatePrompts == 1) return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
                Assert.True(req.ForcePrompt, "Concurrent file creation race must trigger ForcePrompt");
                return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.Denied, "Keep concurrently created file"));
            });
            var raceCreateTools = new WorkspaceFileTools(guard, fakeWorkspace, raceCreateGate);
            SetBeforeCommitHook(raceCreateTools, target =>
            {
                if (raceCreateHookHits++ == 0) File.WriteAllText(target, "created-externally");
            });
            Assert.Contains("\"ok\":false", await raceCreateTools.WriteFileAsync(raceCreateFile, "agent-new", "Late race create"),
                "Denied concurrent create race must abort");
            Assert.Equal(2, raceCreatePrompts, "Concurrent create race must prompt twice");
            Assert.Equal("created-externally", await File.ReadAllTextAsync(raceCreateFile),
                "Concurrently created file must not be overwritten");

            string raceDeleteFile = Path.Combine(configDir, "race-delete.toml");
            await File.WriteAllTextAsync(raceDeleteFile, "delete-v1");
            int raceDeletePrompts = 0;
            int raceDeleteHookHits = 0;
            var raceDeleteGate = new SessionScopedApprovalGate((req, _) =>
            {
                raceDeletePrompts++;
                if (raceDeletePrompts == 1) return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
                Assert.True(req.ForcePrompt, "Late concurrent change before DeleteFile must trigger ForcePrompt");
                return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.Denied, "Keep modified file"));
            });
            var raceDeleteTools = new WorkspaceFileTools(guard, fakeWorkspace, raceDeleteGate);
            SetBeforeCommitHook(raceDeleteTools, target =>
            {
                if (raceDeleteHookHits++ == 0) File.WriteAllText(target, "delete-external-v2");
            });
            Assert.Contains("\"ok\":false", await raceDeleteTools.DeleteFileAsync(raceDeleteFile, "Late race delete"),
                "Denied late concurrent delete must preserve file");
            Assert.Equal(2, raceDeletePrompts, "Late concurrent delete must prompt twice");
            Assert.Equal("delete-external-v2", await File.ReadAllTextAsync(raceDeleteFile),
                "Modified file must remain on disk when locked delete detects hash change");

            // Locked external write handle during DeleteFile must fail closed / re-prompt rather than deleting
            int openHandleDeletePrompts = 0;
            var openHandleDeleteGate = new SessionScopedApprovalGate((req, _) =>
            {
                openHandleDeletePrompts++;
                if (openHandleDeletePrompts == 1) return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
                Assert.True(req.ForcePrompt, "Sharing conflict during DeleteFile must trigger ForcePrompt");
                return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.Denied, "External writer active"));
            });
            var openHandleDeleteTools = new WorkspaceFileTools(guard, fakeWorkspace, openHandleDeleteGate);
            using (new FileStream(raceDeleteFile, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                Assert.Contains("\"ok\":false", await openHandleDeleteTools.DeleteFileAsync(raceDeleteFile, "Delete while external writer open"),
                    "DeleteFile must not delete while an external process holds a writable handle");
            }
            Assert.True(File.Exists(raceDeleteFile) && openHandleDeletePrompts == 2,
                "File open by external writer must remain intact and require reconfirmation");

            // NTFS metadata & Alternate Data Stream preservation via File.Replace
            if (OperatingSystem.IsWindows())
            {
                // Exercise cancellation inside the writer, after CREATE_NEW and before
                // the caller has a digest to use in its normal cleanup path.
                var writer = typeof(WorkspaceFileTools).GetMethod("WriteTempTextAndHashAsync",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
                string partial = Path.Combine(configDir, "canceled.tmp");
                using (var stagingCancellation = new CancellationTokenSource())
                {
                    stagingCancellation.Cancel();
                    try
                    {
                        await (Task<string>)writer.Invoke(null, [partial, "payload", System.Text.Encoding.UTF8, stagingCancellation.Token])!;
                        throw new InvalidOperationException("Canceled staging unexpectedly succeeded");
                    }
                    catch (OperationCanceledException) { }
                    Assert.False(File.Exists(partial), "Canceled staging left a temporary file");
                }
                string guardedParent = Directory.CreateDirectory(Path.Combine(configDir, "guarded")).FullName;
                string guardedPath = Path.Combine(guardedParent, "file.txt");
                await File.WriteAllTextAsync(guardedPath, "before");
                bool renameBlocked = false;
                SetBeforeCommitHook(tools, _ => {
                    try { Directory.Move(guardedParent, guardedParent + "-moved"); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { renameBlocked = true; }
                });
                try
                {
                    Assert.Contains("\"ok\":true", await tools.EditFileAsync(guardedPath, "before", "after", "pin parent"),
                        "An attempted parent rename must leave the authorized path intact");
                    Assert.True(renameBlocked && await File.ReadAllTextAsync(guardedPath) == "after",
                        "Parent directory must be pinned throughout commit");
                }
                finally { SetBeforeCommitHook(tools, null); }
                string metaFile = Path.Combine(pclDir, "preserve-meta.txt");
                await File.WriteAllTextAsync(metaFile, "mode=old\n");
                DateTime originalCreatedUtc = new(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);
                File.SetCreationTimeUtc(metaFile, originalCreatedUtc);
                string adsPath = metaFile + ":pcl_test_stream";
                await File.WriteAllTextAsync(adsPath, "keep-ads-data");

                Assert.Contains("\"ok\":true", await tools.EditFileAsync(metaFile, "mode=old", "mode=edited", "Preserve ADS on edit"),
                    "EditFile should succeed on file with ADS");
                Assert.Equal("keep-ads-data", await File.ReadAllTextAsync(adsPath), "EditFile must preserve NTFS alternate data streams");
                Assert.Equal(originalCreatedUtc, File.GetCreationTimeUtc(metaFile), "EditFile must preserve file creation timestamp");

                Assert.Contains("\"ok\":true", await tools.WriteFileAsync(metaFile, "mode=overwritten\n", "Preserve ADS on overwrite"),
                    "WriteFile overwrite should succeed on file with ADS");
                Assert.Equal("keep-ads-data", await File.ReadAllTextAsync(adsPath), "WriteFile overwrite must preserve NTFS alternate data streams");
                Assert.Equal(originalCreatedUtc, File.GetCreationTimeUtc(metaFile), "WriteFile overwrite must preserve file creation timestamp");
            }

            // Large target memory safety: fs_edit rejects oversized targets; fs_write/fs_delete stream hashes in O(1) memory
            string largeFile = Path.Combine(pclDir, "large-target.bin");
            using (var fs = new FileStream(largeFile, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.SetLength(17L * 1024 * 1024);
            }
            string largeEditRes = await tools.EditFileAsync(largeFile, "needle", "replacement", "Edit oversized target");
            Assert.Contains("\"ok\":false", largeEditRes, "EditFile must reject oversized targets before loading into memory");
            Assert.Contains("too large", largeEditRes, "Oversized edit error should explain size limit");
            Assert.Contains("\"ok\":true", await tools.WriteFileAsync(largeFile, "replaced-small", "Overwrite large target"),
                "WriteFile should hash large existing targets via streaming without OOM");
            Assert.Equal("replaced-small", await File.ReadAllTextAsync(largeFile), "WriteFile should replace large target content");
            using (var fs = new FileStream(largeFile, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.SetLength(17L * 1024 * 1024);
            }
            Assert.Contains("\"ok\":true", await tools.DeleteFileAsync(largeFile, "Delete large target"),
                "DeleteFile should stream-hash and delete large target without OOM");
            Assert.False(File.Exists(largeFile), "Large target should be deleted");
            if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) await RunUnixWorkspaceRegressionsAsync();
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    public static async Task RunSettingsToolsTestsAsync()
    {
        var bridge = new FakeSettingsBridge(LauncherShellKind.GlassWorkbench);
        bridge.Store["GlassUiBackgroundBlur"] = 10;
        bridge.Store["ToolDownloadThread"] = 63;
        bridge.Store["LaunchAdvanceRun"] = "";

        var requestedApprovals = new List<AgentApprovalRequest>();
        var gate = new SessionScopedApprovalGate((req, _) =>
        {
            requestedApprovals.Add(req);
            // Approve L1, deny L2 to verify L2 gating
            return Task.FromResult(req.Tier == AgentApprovalTier.L2HighRisk
                ? new AgentApprovalDecision(AgentApprovalOutcome.Denied, "Blocked L2 in test")
                : new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
        });

        var tools = new LauncherSettingsTools(bridge, gate);

        // 1. Encrypted / account keys must be permanently blocked
        string blockedRead = await tools.GetSettingsAsync(["CacheMsV2OAuthRefresh", "LoginMsJson", "LfSkinSites", "Identify"]);
        Assert.Contains("\"ok\":false", blockedRead, "Blocked credential keys must be rejected");
        string blockedPatch = await tools.PatchSettingsAsync("{\"CacheMsV2OAuthRefresh\":\"hacked\"}", "bad");
        Assert.Contains("permanently blocked", blockedPatch, "Credential keys cannot be patched");

        // 2. ShellScopedSettings maps UiBackgroundBlur -> GlassUiBackgroundBlur on Glass workbench
        string patchOk = await tools.PatchSettingsAsync("{\"UiBackgroundBlur\": 25, \"ToolDownloadThread\": 32}", "Tune blur and threads");
        Assert.Contains("\"ok\":true", patchOk, "L1 patch should succeed");
        Assert.Equal(25, Convert.ToInt32(bridge.Store["GlassUiBackgroundBlur"]), "Glass workbench must update GlassUiBackgroundBlur");
        Assert.Equal(32, Convert.ToInt32(bridge.Store["ToolDownloadThread"]), "Download thread must update");
        Assert.Equal(1, tools.GetUndoHistory().Count, "Undo batch must be recorded");

        // 3. Undo restores previous values
        string undoOk = await tools.UndoSettingsBatchAsync();
        Assert.Contains("\"ok\":true", undoOk, "Undo should succeed");
        Assert.Equal(0, tools.GetUndoHistory().Count, "Undo must also retire the header action");
        Assert.Contains("\"ok\":false", await tools.UndoSettingsBatchAsync(), "A completed batch should not be undone twice");
        Assert.Equal(10, Convert.ToInt32(bridge.Store["GlassUiBackgroundBlur"]), "Blur must revert to 10");
        Assert.Equal(63, Convert.ToInt32(bridge.Store["ToolDownloadThread"]), "Download thread must revert to 63");

        // 4. Out-of-range validation rejects invalid numbers
        string outOfRange = await tools.PatchSettingsAsync("{\"UiBackgroundBlur\": 999}", "invalid");
        Assert.Contains("exceeds maximum", outOfRange, "Range validation must reject 999");

        // 5. High-risk setting (LaunchAdvanceRun) must escalate to L2
        string l2Result = await tools.PatchSettingsAsync("{\"LaunchAdvanceRun\": \"calc.exe\"}", "test L2");
        Assert.Contains("\"ok\":false", l2Result, "Denied L2 must not apply");
        Assert.True(requestedApprovals.Any(r => r.Tier == AgentApprovalTier.L2HighRisk), "LaunchAdvanceRun must trigger L2 approval");
        Assert.Equal("", Convert.ToString(bridge.Store["LaunchAdvanceRun"]), "Denied L2 setting must remain unchanged");

        var before = requestedApprovals.Count;
        string missing = await tools.PatchSettingsAsync("""{"VersionRamType":1}""", "no selection");
        Assert.Contains("\"ok\":false", missing, "No instance should block a scoped change");
        Assert.Equal(before, requestedApprovals.Count, "Do not ask for approval without a target");
        bridge.Selected = "first";
        bridge.Store["first:VersionRamType"] = 2;
        bridge.Store["second:VersionRamType"] = 0;
        var changeSelection = new LauncherSettingsTools(bridge, new SessionScopedApprovalGate((_, _) => {
            bridge.Selected = "second";
            return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
        }));
        await changeSelection.PatchSettingsAsync("""{"VersionRamType":1}""", "selection changed during approval");
        Assert.Equal(1, Convert.ToInt32(bridge.Store["first:VersionRamType"]), "Approval must keep the original target");
        await changeSelection.UndoSettingsBatchAsync();
        Assert.Equal(2, Convert.ToInt32(bridge.Store["first:VersionRamType"]), "Undo must use the original target");
        Assert.Equal(0, Convert.ToInt32(bridge.Store["second:VersionRamType"]), "Changed the new selection instead");
    }

    public static async Task RunAccountToolsTestsAsync()
    {
        var bridge = new FakeAccountBridge();
        var seenTiers = new List<(string Tool, AgentApprovalTier Tier)>();
        var gate = new SessionScopedApprovalGate((req, _) =>
        {
            seenTiers.Add((req.ToolName, req.Tier));
            return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
        });

        var tools = new LauncherAccountTools(bridge, gate);

        string listJson = await tools.ListAccountsAsync();
        Assert.Contains("SteveOfficial", listJson, "Account list should include display name");
        Assert.False(listJson.Contains("SECRET_TOKEN", StringComparison.Ordinal), "Tokens must never appear in account_list");

        string offlineRes = await tools.ManageOfflineAccountAsync("add", "DevPlayer");
        Assert.Contains("\"Success\":true", offlineRes, "Adding offline profile should succeed");
        Assert.True(seenTiers.Any(t => t.Tool == "account_offline_manage" && t.Tier == AgentApprovalTier.L1ScopedWrite), "Offline manage is L1");

        string skinRes = await tools.ManageSkinSiteAsync("add", "LittleSkin", "https://littleskin.cn/api/yggdrasil");
        Assert.Contains("\"Success\":true", skinRes, "Adding skin site should succeed");
        Assert.True(seenTiers.Any(t => t.Tool == "skin_site_manage" && t.Tier == AgentApprovalTier.L2HighRisk), "Skin site mutation is L2");
    }

    public static async Task RunInstanceAndCrashToolsTestsAsync()
    {
        string tempRoot = CreateTempDirectory("ws-inst");
        try
        {
            string pclDir = Path.Combine(tempRoot, "PCL");
            string gameDir = Path.Combine(tempRoot, "MC");
            string instDir = Path.Combine(gameDir, "versions", "CreatePack");
            Directory.CreateDirectory(pclDir);
            Directory.CreateDirectory(Path.Combine(instDir, "mods"));
            Directory.CreateDirectory(Path.Combine(instDir, "config"));
            Directory.CreateDirectory(Path.Combine(instDir, "logs"));
            Directory.CreateDirectory(Path.Combine(instDir, "crash-reports"));

            await File.WriteAllTextAsync(Path.Combine(instDir, "mods", "sodium-0.6.jar"), "jar");
            await File.WriteAllTextAsync(Path.Combine(instDir, "config", "create-client.toml"), "flywheel=true");
            await File.WriteAllTextAsync(Path.Combine(instDir, "logs", "latest.log"), "[ERROR] MixinApplyError");
            await File.WriteAllTextAsync(Path.Combine(instDir, "crash-reports", "crash-2026.txt"), "Crash Report");

            var ws = new FakeWorkspaceBridge(pclDir, gameDir, instDir, "CreatePack");
            var guard = new AgentWorkspaceGuard(ws.GetWorkspaceSnapshot);
            var diag = new FakeDiagnosticsBridge(gameDir, instDir, "CreatePack");
            var gate = new SessionScopedApprovalGate((_, _) => Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce)));
            var tools = new LauncherInstanceTools(diag, guard, gate);

            string layout = await tools.InspectInstanceLayoutAsync();
            Assert.Contains("create-client.toml", layout, "instance_inspect should list config/");
            Assert.Contains("sodium-0.6.jar", layout, "instance_inspect should list mods/");
            Assert.Contains("crash-2026.txt", layout, "instance_inspect should find crash-reports/");

            using var inspection = JsonDocument.Parse(await tools.InspectModsAsync());
            var selection = inspection.RootElement.GetProperty("candidateSelection");
            Assert.Equal(0, selection.GetProperty("total").GetInt32(), "No evidence must remain an empty candidate list");
            var inspect = tools.CreateTools().OfType<AIFunction>().Single(tool => tool.Name == "mod_inspect");
            Assert.Contains("dependencyId", inspect.JsonSchema.ToString(), "mod_inspect should expose an optional dependency filter");
            Assert.Contains("candidateOffset", inspect.JsonSchema.ToString(), "mod_inspect should expose paging");

            diag.Candidates = [new PCLCS.ModCandidateGroup("api", ["renderer 需要 api >=2"],
                Enumerable.Range(0, 23).Select(i => new PCLCS.ModProviderCandidate("api", "API", $"{i}.0.0", $"{i}.0.0",
                    "Fabric", $"bundle-{i}.jar", "nested/api.jar!fabric.mod.json", true, $"bundle-{i}", true,
                    i == 0 ? PCLCS.ModCandidateStatus.Selected : i == 22 ? PCLCS.ModCandidateStatus.Unknown : PCLCS.ModCandidateStatus.Excluded,
                    i == 0 ? PCLCS.ModCandidateReason.SelectedNested : i == 22 ? PCLCS.ModCandidateReason.SelectionBudget : PCLCS.ModCandidateReason.OtherSelection,
                    i == 22 ? "达到求解预算" : "fixture")).ToArray())];
            using var full = JsonDocument.Parse(await tools.InspectModsAsync());
            var first = full.RootElement.GetProperty("candidateSelection");
            Assert.Equal(23, first.GetProperty("total").GetInt32(), "Grouped candidate total");
            Assert.Equal(20, first.GetProperty("nextOffset").GetInt32(), "First page must be bounded");
            Assert.Contains("Selected", first.ToString(), "Machine-readable selection status missing");
            Assert.Contains("Excluded", first.ToString(), "Missing rejection evidence");
            diag.Replacement = new(PCLCS.ModReplacementStatus.Available, "bundle-0.jar", "bundle-1.jar", "1.0.0", "verified locally");
            var reply = await inspect.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?> {
                ["dependencyId"] = "api", ["candidateOffset"] = 20
            }));
            using var last = JsonDocument.Parse(reply!.ToString()!);
            var lastPage = last.RootElement.GetProperty("candidateSelection");
            Assert.Equal(3, lastPage.GetProperty("returned").GetInt32(), "Candidate paging lost versions");
            Assert.True(lastPage.GetProperty("nextOffset").ValueKind == JsonValueKind.Null, "Paging did not end");
            Assert.Contains("SelectionBudget", lastPage.ToString(), "Solver budget reason lost");
            Assert.Equal("Available", lastPage.GetProperty("replacement").GetProperty("status").GetString()!, "No simulated fallback evidence");
            Assert.Contains("bundle-22.jar", lastPage.ToString(), "No owner of the nested provider");
            Assert.Contains("达到求解预算", lastPage.ToString(), "No user-facing reason");
            Assert.False(last.RootElement.TryGetProperty("mods", out _) || last.RootElement.TryGetProperty("ModsDirectory", out _),
                "Focused candidate requests repeated the installed inventory");
            Assert.Equal(0, diag.RestorePoints.Count, "Inspecting candidates must be read-only");

            string crash = await tools.AnalyzeCrashAsync();
            Assert.Contains("MixinApplyError", crash, "crash_analyze should return rule engine & log excerpts");
            Assert.Contains("flywheel-1.0.jar", crash, "crash_analyze should include RecentEnvironmentChanges");

            string toggle = await tools.ToggleModAsync("flywheel-1.0.jar", enable: false, "Conflict with Iris");
            Assert.Contains("\"ok\":true", toggle, "mod_toggle should succeed");
            Assert.Equal(1, diag.RestorePoints.Count, "mod_toggle must create restore point before toggling");
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    public static async Task RunSystemAndWebToolsTestsAsync()
    {
        // 1. HeadTailTextBuffer retains head & tail and elides middle
        var buf = new HeadTailTextBuffer(300);
        buf.Append(new string('A', 200));
        buf.Append(new string('M', 500));
        buf.Append(new string('Z', 250));
        string output = buf.ToString();
        Assert.True(buf.IsTruncated, "Buffer must report truncation");
        Assert.Contains("AAAA", output, "Head must be preserved");
        Assert.Contains("ZZZZ", output, "Tail must be preserved");
        Assert.Contains("omitted", output, "Elision marker must be present");

        // 2. Sensitive env vars stripped
        Assert.True(SystemControlTools.IsSensitiveEnvironmentVariable("OPENAI_API_KEY"), "OPENAI_API_KEY must be stripped");
        Assert.True(SystemControlTools.IsSensitiveEnvironmentVariable("PCL_MS_CLIENT_ID"), "PCL_MS_CLIENT_ID must be stripped");
        Assert.True(SystemControlTools.IsSensitiveEnvironmentVariable("https_proxy"), "Proxy credentials must not be inherited");
        var defaults = new PclAgentOptions();
        Assert.False(defaults.EnableSystemShellTools || defaults.EnableWebSearchTools || defaults.EnableHostedWebSearch,
            "System and network tools must be opt-in");
        Assert.False(SystemControlTools.IsSensitiveEnvironmentVariable("PATH"), "PATH must be kept");

        // 3. Real shell_exec executes bounded command
        string tempRoot = CreateTempDirectory("ws-shell");
        try
        {
            var ws = new FakeWorkspaceBridge(tempRoot, tempRoot, null, null);
            var guard = new AgentWorkspaceGuard(ws.GetWorkspaceSnapshot);
            var gate = new SessionScopedApprovalGate((_, _) => Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce)));
            var sysTools = new SystemControlTools(guard, gate);

            string shellRes = OperatingSystem.IsWindows()
                ? await sysTools.ExecuteShellAsync("Write-Output 'PCLLF_SHELL_OK'", tempRoot, "powershell", 15)
                : await sysTools.ExecuteShellAsync("printf '%s\\n' 'PCLLF_SHELL_OK'", tempRoot, "sh", 15);
            Assert.Contains("\"ok\":true", shellRes, "shell_exec should exit 0");
            Assert.Contains("PCLLF_SHELL_OK", shellRes, "shell_exec should capture stdout");
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }

        // 4. SSRF protection blocks loopback, metadata IP, and LAN IPs
        Assert.True(WebPageFetcher.IsBlockedIpAddress(IPAddress.Loopback), "127.0.0.1 must be blocked");
        Assert.True(WebPageFetcher.IsBlockedIpAddress(IPAddress.Parse("169.254.169.254")), "Cloud metadata IP must be blocked");
        Assert.True(WebPageFetcher.IsBlockedIpAddress(IPAddress.Parse("192.168.1.5")), "Private 192.168/16 must be blocked");
        Assert.False(WebPageFetcher.IsBlockedIpAddress(IPAddress.Parse("1.1.1.1")), "Public IP 1.1.1.1 must be allowed");

        using var http = new HttpClient();
        var fetcher = new WebPageFetcher(http);
        WebFetchResult blockedFetch = await fetcher.FetchAsync("http://127.0.0.1:8080/secret");
        Assert.False(blockedFetch.Success, "Fetching loopback URL must fail");
        Assert.Contains("SSRF", blockedFetch.Error ?? "", "Error should cite SSRF guard");

        // 5. HTML extraction & DuckDuckGo parser
        (string? title, string cleaned) = HtmlContentCleaner.ExtractReadableText(
            "<html><head><title>Crash Fix</title><script>alert(1)</script></head><body><h1>Sodium Issue</h1><p>Disable chunk fading.</p></body></html>");
        Assert.Equal("Crash Fix", title, "Title extracted");
        Assert.Contains("Disable chunk fading.", cleaned, "Body text extracted");
        Assert.False(cleaned.Contains("alert(1)", StringComparison.Ordinal), "Script content removed");

        var ddgHits = ConfigurableWebSearchProvider.ParseDuckDuckGoHtml(
            """<a class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fmodrinth.com%2Fmod%2Fsodium">Sodium Mod</a><a class="result__snippet">Fast renderer</a>""",
            5);
        Assert.Equal(1, ddgHits.Count, "DDG parser should extract 1 hit");
        Assert.Equal("https://modrinth.com/mod/sodium", ddgHits[0].Url, "DDG redirect URL must be unwrapped");
    }

    public static async Task RunHarnessSteeringIntegrationTestsAsync()
    {
        string tempRoot = CreateTempDirectory("ws-harness");
        try
        {
            string pclDir = Path.Combine(tempRoot, "PCL");
            string gameDir = Path.Combine(tempRoot, "MC");
            string instDir = Path.Combine(gameDir, "versions", "SteerPack");
            Directory.CreateDirectory(pclDir);
            Directory.CreateDirectory(instDir);

            var ws = new FakeWorkspaceBridge(pclDir, gameDir, instDir, "SteerPack");
            var diag = new FakeDiagnosticsBridge(gameDir, instDir, "SteerPack");
            var gate = new SessionScopedApprovalGate((_, _) => Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce)));

            PclAgentSession? activeSession = null;
            bool steeringInjected = false;

            // Hook into diagnostics tool execution to simulate the user sending a Codex-style mid-turn steering message
            // right while the agent is busy running crash_analyze!
            diag.OnBeforeAnalyzeCrashAsync = async () =>
            {
                if (!steeringInjected && activeSession is not null)
                {
                    steeringInjected = true;
                    await activeSession.EnqueueSteeringMessageAsync("中途插话：先别动 Create，重点看 Flywheel 和 Sodium。");
                }
            };

            var fakeLlm = new SteeringVerifyingFakeChatClient();
            using (var repair = new PclAgentRuntime(new SteeringVerifyingFakeChatClient(),
                new LauncherAgentHostBridges { Workspace = ws, Diagnostics = diag }, gate, new PclAgentOptions {
                    EnableSystemShellTools = true, EnableWebSearchTools = true, EnableFileMemory = true, EnableAgentSkills = true,
                    ExtraTools = [new LauncherRepairTools(() => null).CreateTool(),
                        AIFunctionFactory.Create(() => "unexpected", "extra_test")]
                }))
            {
                Assert.True(repair.RegisteredTools.Count == 1 && repair.RegisteredTools[0].Name == LauncherRepairTools.ToolName,
                    "A repair session exposed unapproved operations.");
                var metrics = repair.GetStaticContextBreakdown();
                Assert.True(metrics.McpToolCount == 0 && metrics.SkillCount == 0 && metrics.BuiltInToolCount == 1,
                    "Local repair status was counted as an external service.");
            }
            using var runtime = new PclAgentRuntime(
                fakeLlm,
                new LauncherAgentHostBridges { Workspace = ws, Diagnostics = diag },
                gate,
                new PclAgentOptions
                {
                    EnableHostedWebSearch = false,
                    EnableWebSearchTools = false,
                    EnableSystemShellTools = false,
                    MaxContextWindowTokens = 64_000,
                    MaxOutputTokens = 4_096
                });

            activeSession = await runtime.CreateSessionAsync();
            Assert.True(activeSession.SupportsMidTurnSteering, "HarnessAgent must expose MessageInjectingChatClient for mid-turn steering");
            var late = new ChatMessage(ChatRole.User, "late message") { MessageId = "late" };
            await activeSession.EnqueueSteeringMessageAsync(late);
            Assert.True((await activeSession.PendingSteeringIdsAsync(reclaim: true)).SetEquals(["late"]) &&
                (await activeSession.GetPendingSteeringMessagesAsync()).Count == 0,
                "Undelivered injections must be reclaimed without replay in the following turn.");

            AgentResponse finalResponse = await activeSession.RunAsync("帮我分析这个整合包为什么崩溃了");

            Assert.True(steeringInjected, "Mid-turn steering message must have been enqueued during tool execution");
            Assert.True(fakeLlm.ObservedSteeringMessage, "Second model turn must receive the mid-turn injected user steering message");
            Assert.Contains("Flywheel", finalResponse.Text, "Final response must reflect the mid-turn steering instruction");
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    public static async Task RunModelCatalogAndReasoningTestsAsync()
    {
        // 1. Endpoint normalization
        Assert.Equal(
            "https://api.deepseek.com/v1/models",
            AgentModelCatalogService.BuildModelsEndpointUrl(AgentModelProviderKind.OpenAICompatible, "https://api.deepseek.com/v1/"),
            "OpenAI-compatible models endpoint");
        Assert.Equal(
            "https://api.anthropic.com/v1/models",
            AgentModelCatalogService.BuildModelsEndpointUrl(AgentModelProviderKind.Anthropic, "https://api.anthropic.com"),
            "Anthropic models endpoint");
        Assert.Equal(
            "https://proxy.example.com/v1/models",
            AgentModelCatalogService.BuildModelsEndpointUrl(AgentModelProviderKind.Anthropic, "https://proxy.example.com/v1/messages"),
            "Anthropic /v1/messages normalization");

        // 2. OpenAI & Anthropic HTTP discovery + chat-first sorting + Ollama fallback
        var fakeHttp = new HttpClient(new FakeModelCatalogHandler());

        AgentModelDiscoveryResult openAiRes = await AgentModelCatalogService.FetchModelsAsync(
            AgentModelProviderKind.OpenAICompatible,
            "https://api.example.com/v1",
            "sk-test-123",
            fakeHttp);
        Assert.Equal(3, openAiRes.Models.Count, "OpenAI deduped model count");
        Assert.Equal("deepseek-chat", openAiRes.Models[0].Id, "Chat models sorted first");
        Assert.Equal("text-embedding-3-large", openAiRes.Models[^1].Id, "Embedding model sorted after chat models");

        AgentModelDiscoveryResult anthRes = await AgentModelCatalogService.FetchModelsAsync(
            AgentModelProviderKind.Anthropic,
            "https://anthropic.example.com",
            "sk-ant-test",
            fakeHttp);
        Assert.Equal(2, anthRes.Models.Count, "Anthropic model count");
        Assert.Equal("claude-opus-4-6", anthRes.Models[0].Id, "Anthropic first model");

        AgentModelDiscoveryResult ollamaRes = await AgentModelCatalogService.FetchModelsAsync(
            AgentModelProviderKind.OpenAICompatible,
            "http://127.0.0.1:11434/v1",
            string.Empty,
            fakeHttp);
        Assert.Equal(1, ollamaRes.Models.Count, "Ollama /api/tags fallback model count");
        Assert.Equal("qwen2.5-coder:14b", ollamaRes.Models[0].Id, "Ollama model parsed");

        // 3. ReasoningEffort propagation into HarnessAgent ChatOptions
        string tempRoot = CreateTempDirectory("reasoning");
        try
        {
            string pclDir = Path.Combine(tempRoot, "PCL");
            string gameDir = Path.Combine(tempRoot, "Game");
            Directory.CreateDirectory(pclDir);
            Directory.CreateDirectory(gameDir);

            var fakeLlm = new SteeringVerifyingFakeChatClient();
            var bridges = new LauncherAgentHostBridges
            {
                Workspace = new FakeWorkspaceBridge(pclDir, gameDir, null, null)
            };
            using var runtime = new PclAgentRuntime(
                fakeLlm,
                bridges,
                new SessionScopedApprovalGate((req, _) => Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce))),
                new PclAgentOptions
                {
                    EnableSystemShellTools = false,
                    EnableWebSearchTools = false,
                    ReasoningEffort = AgentReasoningEffortLevel.High
                });

            PclAgentSession session = await runtime.CreateSessionAsync();
            await session.RunAsync("测试推理强度");
            Assert.Equal(ReasoningEffort.High, fakeLlm.ObservedReasoningEffort, "ReasoningEffort.High must propagate to ChatOptions.Reasoning.Effort");
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    public static async Task RunPromptSkillsAndMcpTestsAsync()
    {
        // 1. Prompt engineering: KV-cache static prefix, Living (予生) persona, zero private QQ leakage, dynamic capability flags
        var snapA = AgentWorkspaceGuard.BuildSnapshot(@"C:\PCL_A", @"G1>D:\MC_A", @"D:\MC_A", activeInstanceDirectory: @"D:\MC_A\versions\1.21.1", activeInstanceName: "1.21.1-Fabric");
        var snapB = AgentWorkspaceGuard.BuildSnapshot(@"C:\PCL_B", @"G2>E:\MC_B", @"E:\MC_B", activeInstanceDirectory: @"E:\MC_B\versions\1.20.1", activeInstanceName: "1.20.1-Forge");

        string promptA = PclAgentRuntime.BuildSystemInstructions(
            snapA,
            extraInstructions: "用户偏好中文回答",
            capabilities: new AgentPromptCapabilities(
                SystemShellEnabled: false,
                WebSearchEnabled: true,
                HostedWebSearchEnabled: false,
                SkillsEnabled: true,
                ConnectedMcpServers: ["github", "rcon"]));

        string promptB = PclAgentRuntime.BuildSystemInstructions(
            snapB,
            extraInstructions: null,
            capabilities: new AgentPromptCapabilities(
                SystemShellEnabled: true,
                WebSearchEnabled: false,
                HostedWebSearchEnabled: false,
                SkillsEnabled: false,
                ConnectedMcpServers: Array.Empty<string>()));

        Assert.True(promptA.StartsWith(PclAgentRuntime.StaticSystemPromptPrefix, StringComparison.Ordinal), "Prompt A starts with invariant static prefix");
        Assert.True(promptB.StartsWith(PclAgentRuntime.StaticSystemPromptPrefix, StringComparison.Ordinal), "Prompt B starts with invariant static prefix");
        Assert.Contains("予生", promptA, "Living persona name present");
        Assert.Contains("禁止使用括号动作旁白", promptA, "Living style discipline present");
        Assert.False(promptA.Contains("1689233808", StringComparison.Ordinal), "No personal QQ id in prompt");
        Assert.False(promptA.Contains("3490215008", StringComparison.Ordinal), "No bot QQ id in prompt");
        Assert.Contains("github, rcon", promptA, "Connected MCP server names listed in dynamic section");
        Assert.Contains("System shell & process tools: disabled", promptA, "Disabled shell flag reflected");
        Assert.Contains("System shell & process tools: enabled", promptB, "Enabled shell flag reflected");
        Assert.Contains("用户偏好中文回答", promptA, "Extra instructions appended at tail");

        // 2. Built-in + Custom Skills discovery and user override
        string tempRoot = CreateTempDirectory("skills-mcp");
        try
        {
            string skillsDir = Path.Combine(tempRoot, "skills");
            PclAgentSkillsCatalog.EnsureUserSkillsDirectory(skillsDir);
            Assert.True(File.Exists(Path.Combine(skillsDir, "README.txt")), "EnsureUserSkillsDirectory creates README.txt");

            IReadOnlyList<AgentSkillSummary> builtInOnly = await PclAgentSkillsCatalog.DiscoverSkillsSummaryAsync([skillsDir], includeBuiltInSkills: true);
            Assert.Equal(3, builtInOnly.Count, "3 built-in MC skills discovered");
            Assert.True(builtInOnly.Any(s => s.Name == "mc-crash-diagnosis" && s.IsBuiltIn), "mc-crash-diagnosis built-in present");
            Assert.True(builtInOnly.Any(s => s.Name == "mc-mod-shader-conflict" && s.IsBuiltIn), "mc-mod-shader-conflict built-in present");
            Assert.True(builtInOnly.Any(s => s.Name == "mc-performance-tuning" && s.IsBuiltIn), "mc-performance-tuning built-in present");

            string customSkillDir = Path.Combine(skillsDir, "my-modpack-guide");
            Directory.CreateDirectory(customSkillDir);
            File.WriteAllText(Path.Combine(customSkillDir, "SKILL.md"), """
                ---
                name: my-modpack-guide
                description: Custom modpack triage checklist
                ---

                # Custom Guide
                Check kubejs logs first.
                """);

            string overrideSkillDir = Path.Combine(skillsDir, "mc-crash-diagnosis");
            Directory.CreateDirectory(overrideSkillDir);
            File.WriteAllText(Path.Combine(overrideSkillDir, "SKILL.md"), """
                ---
                name: mc-crash-diagnosis
                description: Overridden crash triage by user
                ---

                # User Override
                Run custom crash check.
                """);

            IReadOnlyList<AgentSkillSummary> withCustom = await PclAgentSkillsCatalog.DiscoverSkillsSummaryAsync([skillsDir], includeBuiltInSkills: true);
            Assert.Equal(4, withCustom.Count, "Built-in (3) + custom (1) with override merged = 4");
            AgentSkillSummary customFound = withCustom.Single(s => s.Name == "my-modpack-guide");
            Assert.False(customFound.IsBuiltIn, "Custom skill is marked non-built-in");
            AgentSkillSummary overridden = withCustom.Single(s => s.Name == "mc-crash-diagnosis");
            Assert.Equal("Overridden crash triage by user", overridden.Description, "User skill overrides built-in skill of same name");

            // 3. MCP template + JSONC parser + L2 approval gate & untrusted data framing
            string mcpPath = Path.Combine(tempRoot, "mcp.json");
            AgentMcpManager.EnsureTemplateFile(mcpPath);
            IReadOnlyList<McpServerDefinition> templateDefs = AgentMcpManager.LoadConfigFile(mcpPath);
            Assert.Equal(2, templateDefs.Count, "Template defines 2 example servers");
            Assert.True(templateDefs.All(d => !d.Enabled), "Template example servers are disabled by default");

            const string sampleJsonc = """
                {
                  // JSONC comment allowed
                  "mcpServers": {
                    "rcon-local": {
                      "command": "node",
                      "args": ["rcon.js", "--port", "25575"],
                      "env": { "RCON_HOST": "127.0.0.1" },
                    },
                    "wiki-http": {
                      "url": "https://wiki.example.com/mcp",
                      "headers": { "X-Client": "PCLLF" }
                    },
                    "disabled-a": {
                      "command": "npx",
                      "disabled": true
                    },
                    "disabled-b": {
                      "url": "http://127.0.0.1:9000/mcp",
                      "enabled": false
                    }
                  }
                }
                """;
            IReadOnlyList<McpServerDefinition> parsed = AgentMcpManager.ParseConfigJson(sampleJsonc);
            Assert.Equal(4, parsed.Count, "Parsed 4 MCP server definitions");
            McpServerDefinition rcon = parsed.Single(d => d.Name == "rcon-local");
            Assert.Equal(McpServerTransportKind.Stdio, rcon.Transport, "rcon-local is stdio");
            Assert.True(rcon.Enabled, "rcon-local enabled");
            Assert.Equal("node", rcon.Command, "rcon-local command");
            Assert.Equal(3, rcon.Arguments!.Count, "rcon-local args count");

            McpServerDefinition wiki = parsed.Single(d => d.Name == "wiki-http");
            Assert.Equal(McpServerTransportKind.Http, wiki.Transport, "wiki-http is http");
            Assert.True(wiki.Enabled, "wiki-http enabled");
            Assert.Equal("PCLLF", wiki.Headers!["X-Client"], "wiki-http header");
            Assert.False(parsed.Single(d => d.Name == "disabled-a").Enabled, "disabled: true respected");
            Assert.False(parsed.Single(d => d.Name == "disabled-b").Enabled, "enabled: false respected");

            // Gated external MCP tool enforcement
            int innerCalls = 0;
            AIFunction inner = AIFunctionFactory.Create((string msg) =>
            {
                innerCalls++;
                return $"echo:{msg}";
            }, name: "echo", description: "Echo test");

            AgentApprovalTier? observedTier = null;
            var denyGate = new SessionScopedApprovalGate((req, _) =>
            {
                observedTier = req.Tier;
                return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.Denied, "user denied"));
            });

            AIFunction gatedDenied = AgentMcpManager.CreateGatedExternalTool("demo", "mcp_demo_echo", inner, denyGate);
            object? deniedResult = await gatedDenied.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?> { ["msg"] = "hi" }));
            Assert.Equal(AgentApprovalTier.L2HighRisk, observedTier, "External MCP tool requires L2HighRisk approval");
            Assert.Equal(0, innerCalls, "Denied MCP tool must not execute inner function");
            Assert.Contains("\"denied\":true", deniedResult?.ToString() ?? "", "Denied result reports denied=true");

            var allowGate = new SessionScopedApprovalGate((_, _) =>
                Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce)));
            AIFunction gatedAllowed = AgentMcpManager.CreateGatedExternalTool("demo", "mcp_demo_echo", inner, allowGate);
            object? allowedResult = await gatedAllowed.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?> { ["msg"] = "hello" }));
            string allowedText = allowedResult?.ToString() ?? "";
            Assert.Equal(1, innerCalls, "Approved MCP tool executes inner function once");
            Assert.Contains("[EXTERNAL_MCP_CONTENT server=\"demo\" tool=\"echo\"", allowedText, "Approved output wrapped with untrusted-data header");
            Assert.Contains("echo:hello", allowedText, "Approved output includes inner result");
            Assert.Contains("[/EXTERNAL_MCP_CONTENT]", allowedText, "Approved output wrapped with closing tag");
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    private static string CreateTempDirectory(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"PCLLF-AgentTests-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch { }
    }

    private sealed class LegacyWorkspaceBridge(string pclDir, string gameDir, string? instDir, string? instName) : ILauncherWorkspaceBridge
    {
        public AgentWorkspaceSnapshot GetWorkspaceSnapshot() =>
            AgentWorkspaceGuard.BuildSnapshot(pclDir, $"Game>{gameDir}", gameDir, activeInstanceDirectory: instDir, activeInstanceName: instName);

        public bool IsPathInLockedInstance(string fullPath, out string? instanceName)
        {
            instanceName = null;
            return false;
        }

        public Task<LauncherRestorePointInfo?> EnsureRestorePointAsync(string targetPath, string reason, CancellationToken cancellationToken = default) =>
            Task.FromResult<LauncherRestorePointInfo?>(null);
    }

    private sealed class FakeWorkspaceBridge(string pclDir, string gameDir, string? instDir, string? instName) : ILauncherWorkspaceBridge
    {
        private readonly object _lockGate = new();
        private readonly HashSet<string> _heldLocks = new(StringComparer.OrdinalIgnoreCase);

        public string? LockedInstance { get; set; }
        public bool FailRestorePoint { get; set; }
        public bool CancelRestorePoint { get; set; }
        public List<LauncherRestorePointInfo> RestorePointsCreated { get; } = [];

        public Action? SnapshotRequested { get; set; }
        public AgentWorkspaceSnapshot GetWorkspaceSnapshot()
        {
            SnapshotRequested?.Invoke();
            return AgentWorkspaceGuard.BuildSnapshot(pclDir, $"Game>{gameDir}", gameDir, activeInstanceDirectory: instDir, activeInstanceName: instName);
        }

        public bool IsPathInLockedInstance(string fullPath, out string? instanceName)
        {
            if (TryResolveInstanceKey(fullPath, out string? key, out string? name))
            {
                lock (_lockGate)
                {
                    if (_heldLocks.Contains(key!))
                    {
                        instanceName = name;
                        return true;
                    }
                }
            }

            if (LockedInstance is not null && instDir is not null && AgentWorkspaceGuard.IsPathWithinRoot(fullPath, instDir))
            {
                instanceName = LockedInstance;
                return true;
            }

            instanceName = null;
            return false;
        }

        public bool TryAcquireInstanceWriteLock(string fullPath, string reason, out IDisposable? lease, out string? lockedInstanceName)
        {
            lease = null;
            if (IsPathInLockedInstance(fullPath, out lockedInstanceName))
            {
                return false;
            }

            if (!TryResolveInstanceKey(fullPath, out string? key, out string? name))
            {
                lockedInstanceName = null;
                return true;
            }

            lock (_lockGate)
            {
                if (!_heldLocks.Add(key!))
                {
                    lockedInstanceName = name;
                    return false;
                }
            }

            lease = new HeldLockLease(this, key!);
            lockedInstanceName = null;
            return true;
        }

        private bool TryResolveInstanceKey(string fullPath, out string? key, out string? name)
        {
            string? norm = AgentWorkspaceGuard.TryNormalizePath(fullPath);
            if (norm is null)
            {
                key = null;
                name = null;
                return false;
            }

            if (instDir is not null)
            {
                string? normInst = AgentWorkspaceGuard.TryNormalizePath(instDir);
                if (normInst is not null && AgentWorkspaceGuard.IsPathWithinRoot(norm, normInst))
                {
                    key = normInst;
                    name = instName ?? Path.GetFileName(normInst);
                    return true;
                }
            }

            string? normGame = AgentWorkspaceGuard.TryNormalizePath(gameDir);
            string? normPcl = AgentWorkspaceGuard.TryNormalizePath(pclDir);
            if (normGame is not null && !string.Equals(normGame, normPcl, StringComparison.OrdinalIgnoreCase))
            {
                string versionsDir = Path.Combine(normGame, "versions");
                if (AgentWorkspaceGuard.IsPathWithinRoot(norm, versionsDir)
                    && !string.Equals(norm, versionsDir, StringComparison.OrdinalIgnoreCase))
                {
                    string rel = Path.GetRelativePath(versionsDir, norm);
                    int sep = rel.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
                    string child = sep >= 0 ? rel[..sep] : rel;
                    if (!string.IsNullOrWhiteSpace(child) && child is not "." and not "..")
                    {
                        key = Path.Combine(versionsDir, child);
                        name = child;
                        return true;
                    }
                }
            }

            key = null;
            name = null;
            return false;
        }

        private sealed class HeldLockLease(FakeWorkspaceBridge owner, string key) : IDisposable
        {
            private int _disposed;
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                lock (owner._lockGate)
                {
                    owner._heldLocks.Remove(key);
                }
            }
        }

        public Task<LauncherRestorePointInfo?> EnsureRestorePointAsync(string targetPath, string reason, CancellationToken cancellationToken = default)
        {
            if (CancelRestorePoint)
            {
                throw new OperationCanceledException(cancellationToken);
            }
            if (instDir is not null && AgentWorkspaceGuard.IsPathWithinRoot(targetPath, instDir))
            {
                if (FailRestorePoint)
                {
                    return Task.FromResult<LauncherRestorePointInfo?>(null);
                }

                var rp = new LauncherRestorePointInfo($"rp-{RestorePointsCreated.Count + 1}", DateTimeOffset.UtcNow, reason, instName ?? "Instance");
                RestorePointsCreated.Add(rp);
                return Task.FromResult<LauncherRestorePointInfo?>(rp);
            }

            return Task.FromResult<LauncherRestorePointInfo?>(null);
        }
    }

    private sealed class FakeSettingsBridge(LauncherShellKind shell) : ILauncherSettingsBridge
    {
        public string? Selected { get; set; }
        public Task<string?> ResolveInstancePathAsync(string? instanceId, CancellationToken cancellationToken) =>
            Task.FromResult(instanceId ?? Selected);
        public LauncherShellKind ActiveShell => shell;
        public Dictionary<string, object?> Store { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<object?> GetSettingAsync(string key, string? instanceId = null, CancellationToken cancellationToken = default)
        {
            string fullKey = instanceId is null ? key : $"{instanceId}:{key}";
            return Task.FromResult(Store.TryGetValue(fullKey, out object? v) ? v : null);
        }

        public Task SetSettingAsync(string key, object? value, string? instanceId = null, CancellationToken cancellationToken = default)
        {
            string fullKey = instanceId is null ? key : $"{instanceId}:{key}";
            Store[fullKey] = value;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeAccountBridge : ILauncherAccountBridge
    {
        public Task<LauncherAccountsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new LauncherAccountsSnapshot(
                "microsoft",
                "SteveOfficial",
                [new LauncherAccountSummary("microsoft", "SteveOfficial", "00000000-0000-0000-0000-000000000001", true, "Valid")],
                ["OfflineSteve"],
                [new LauncherSkinSiteSummary("ExampleSite", "https://example.com/api/yggdrasil", false)]));

        public Task<LauncherAccountActionResult> SwitchAccountAsync(string provider, string accountIdentifier, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LauncherAccountActionResult(true, $"Switched to {provider}:{accountIdentifier}", accountIdentifier));

        public Task<LauncherAccountActionResult> ManageOfflineProfileAsync(string action, string playerName, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LauncherAccountActionResult(true, $"Offline {action}: {playerName}", playerName));

        public Task<LauncherAccountActionResult> StartMicrosoftSignInAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new LauncherAccountActionResult(true, "OAuth completed locally", "SteveOfficial"));

        public Task<LauncherAccountActionResult> SignOutMicrosoftAsync(string? accountIdentifier = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LauncherAccountActionResult(true, "Signed out"));

        public Task<LauncherAccountActionResult> ManageSkinSiteAsync(string action, string? name, string? apiUrl, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LauncherAccountActionResult(true, $"SkinSite {action} ok: {name}"));

        public Task<LauncherAccountActionResult> ResetCredentialsAsync(string provider, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LauncherAccountActionResult(true, $"Reset cache for {provider}"));
    }

    private sealed class FakeDiagnosticsBridge(string gameDir, string instDir, string instName) : ILauncherDiagnosticsBridge
    {
        public List<LauncherRestorePointInfo> RestorePoints { get; } = [];
        public Func<Task>? OnBeforeAnalyzeCrashAsync { get; set; }
        public IReadOnlyList<PCLCS.ModCandidateGroup> Candidates { get; set; } = [];
        public PCLCS.ModReplacementEvidence? Replacement { get; set; }

        public Task<IReadOnlyList<LauncherInstanceSummary>> ListInstancesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LauncherInstanceSummary>>(
            [
                new LauncherInstanceSummary(instName, instName, gameDir, instDir, "1.21.1", "Fabric 0.16.9", true, true, false)
            ]);

        public Task<LauncherModInspectionResult> InspectModsAsync(string? instanceId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LauncherModInspectionResult(
                instName,
                Path.Combine(instDir, "mods"),
                [new LauncherModEntry("sodium-0.6.jar", Path.Combine(instDir, "mods", "sodium-0.6.jar"), "sodium", "Sodium", "0.6.0", "Fabric", true)],
                [new LauncherModIssue("Error", "Incompatible", "flywheel", "Flywheel conflicts with Sodium renderer.")]) { CandidateGroups = Candidates, Replacement = Replacement });

        public async Task<LauncherCrashAnalysisResult> AnalyzeCrashAsync(string? instanceId = null, CancellationToken cancellationToken = default)
        {
            if (OnBeforeAnalyzeCrashAsync is not null)
            {
                await OnBeforeAnalyzeCrashAsync().ConfigureAwait(false);
            }

            return new LauncherCrashAnalysisResult(
                instName,
                Path.Combine(instDir, "crash-reports", "crash-2026.txt"),
                Path.Combine(instDir, "logs", "latest.log"),
                "检测到渲染 MixinApplyError 冲突",
                [new LauncherEnvironmentChangeItem("Added", "mods/flywheel-1.0.jar", "Newly added since last healthy launch")],
                "org.spongepowered.asm.mixin.transformer.throwables.MixinApplyError");
        }

        public Task<IReadOnlyList<LauncherRestorePointInfo>> ListRestorePointsAsync(string? instanceId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LauncherRestorePointInfo>>(RestorePoints);

        public Task<LauncherRestorePointInfo> CreateRestorePointAsync(string reason, string? instanceId = null, CancellationToken cancellationToken = default)
        {
            var rp = new LauncherRestorePointInfo($"rp-{RestorePoints.Count + 1}", DateTimeOffset.UtcNow, reason, instName);
            RestorePoints.Add(rp);
            return Task.FromResult(rp);
        }

        public Task<string> ToggleModAsync(string fileNameOrModId, bool enable, string? instanceId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult($"Mod '{fileNameOrModId}' set enabled={enable}");

        public Task<IReadOnlyList<LauncherResourceSearchHit>> SearchResourcesAsync(
            string query, string resourceType = "mod", string? minecraftVersion = null, string? loader = null, int limit = 10, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LauncherResourceSearchHit>>(
            [
                new LauncherResourceSearchHit("Modrinth", "AANobbMI", "Sodium", "Modern rendering engine", "https://modrinth.com/mod/sodium", ["fabric", "neoforge"])
            ]);
    }

    private sealed class FakeModelCatalogHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.ToString();
            if (url == "https://api.example.com/v1/models")
            {
                Assert.Equal("Bearer", request.Headers.Authorization?.Scheme, "OpenAI Bearer scheme");
                Assert.Equal("sk-test-123", request.Headers.Authorization?.Parameter, "OpenAI Bearer token");
                return Task.FromResult(JsonOk("""{"data":[{"id":"text-embedding-3-large"},{"id":"gpt-5.4"},{"id":"deepseek-chat"},{"id":"gpt-5.4"}]}"""));
            }

            if (url == "https://anthropic.example.com/v1/models")
            {
                Assert.True(request.Headers.TryGetValues("x-api-key", out var keys) && keys.Single() == "sk-ant-test", "Anthropic x-api-key header");
                Assert.True(request.Headers.TryGetValues("anthropic-version", out var vers) && vers.Single() == "2023-06-01", "Anthropic version header");
                return Task.FromResult(JsonOk("""{"data":[{"id":"claude-sonnet-4-6","display_name":"Claude Sonnet 4.6"},{"id":"claude-opus-4-6","display_name":"Claude Opus 4.6"}]}"""));
            }

            if (url == "http://127.0.0.1:11434/v1/models")
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
            }

            if (url == "http://127.0.0.1:11434/api/tags")
            {
                return Task.FromResult(JsonOk("""{"models":[{"name":"qwen2.5-coder:14b"}]}"""));
            }

            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }

        private static HttpResponseMessage JsonOk(string json) =>
            new(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
            };
    }

    private sealed class SteeringVerifyingFakeChatClient : IChatClient
    {
        private int _callCount;
        public bool ObservedSteeringMessage { get; private set; }
        public ReasoningEffort? ObservedReasoningEffort { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            ObservedReasoningEffort = options?.Reasoning?.Effort;
            int step = Interlocked.Increment(ref _callCount);
            List<ChatMessage> list = messages.ToList();

            if (step == 1 && list.Any(m => m.Role == ChatRole.User && (m.Text?.Contains("崩溃", StringComparison.Ordinal) ?? false)))
            {
                var call = new FunctionCallContent("call-crash-1", "crash_analyze", new Dictionary<string, object?>());
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [call])));
            }

            if (list.Any(m => m.Role == ChatRole.User && (m.Text?.Contains("中途插话", StringComparison.Ordinal) ?? false)))
            {
                ObservedSteeringMessage = true;
            }

            string reply = ObservedSteeringMessage
                ? "已收到中途插话：不改动 Create，已定位到 Flywheel 与 Sodium 的 MixinApplyError 冲突。"
                : "未收到中途插话。";

            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply)));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ChatResponse resp = await GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
            foreach (ChatResponseUpdate update in resp.ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType.IsInstanceOfType(this) ? this : null;

        public void Dispose() { }
    }
}
