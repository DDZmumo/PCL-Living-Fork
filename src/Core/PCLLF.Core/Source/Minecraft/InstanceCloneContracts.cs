// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public class InstanceCloneOptionsData { public bool CopySaves, CopyScreenshots, CopyServers; }
public class InstanceCloneResultData { public string? Name, VersionFolder; public int FileCount; public long Bytes; }
public class InstanceCloneMigrationChangeData { public string? Relative, Kind; }
public class InstanceCloneMigrationPlanData<TChange> where TChange : InstanceCloneMigrationChangeData {
    public string? SourceVersionFolder, SourceGameRoot, CloneVersionFolder, OldMinecraft, NewMinecraft;
    public List<TChange> Changes = new();
    public Dictionary<string, string>? SourceFiles, CloneFiles;
    public string? OriginHash;
    internal Applications.BackupTarget? SourceBinding, CloneBinding;
}

public sealed class InstanceCloneHost<TInstance> where TInstance : class {
    // Desktop profiles use the vanilla Minecraft id independently of the instance folder name.
    public bool PreserveMinecraftId;
    public Func<string, string> RemoveExtendedPrefix = null!, RelativePath = null!, SafeName = null!, AddSlashSuffix = null!;
    public Action<string, string> EnsureWithin = null!;
    public Func<string, string, bool> SamePath = null!;
    public Func<string, bool> HasActiveGame = null!, HasPending = null!;
    public Func<TInstance, string> VersionPath = null!, VanillaName = null!;
    public Func<TInstance, bool> IsFool = null!, IsSnapshot = null!, HasModLoaders = null!, ApiType = null!;
    public Func<int> IsolationMode = null!;
    public Func<string, string, string, CancellationToken, string> CaptureEnvironment = null!;
    public Action<string, string, List<Tuple<string, string?, string?>>, CancellationToken, Action<int>?> ApplyTransaction = null!;
}

public sealed class InstanceCloneWork : Applications.BackupWork {
    public Action ReleaseBusy = null!;
}
public sealed class InstanceCloneWorkflowHost<TInstance> where TInstance : class {
    public Func<Applications.LauncherSession> Session = null!;
    public Func<TInstance, string> VersionPath = null!, Name = null!;
    public Func<string, TInstance> CreateInstance = null!;
    public Func<string, bool> IsBusy = null!;
    public Action<string, bool> Hint = null!;
    public Func<string, string, string, string, bool, int> Confirm = null!;
    public Action<TInstance> ResetSettingsCache = null!;
    public Func<TInstance, string, CancellationToken, string> CaptureInstance = null!;
    public Func<string, string> HistoryStore = null!;
    public Action NotifyChanged = null!;
    public Action<TInstance, InstanceCloneWork> StartWork = null!;
}

public class InstanceCloneGroupNodeData<TNode> where TNode : InstanceCloneGroupNodeData<TNode> {
    public string? VersionFolder, DeclaredSourceFolder, ParentFolder;
    public List<TNode> Children = new();
}
public class InstanceCloneGroupSetData<TNode> where TNode : InstanceCloneGroupNodeData<TNode> {
    public List<TNode> Roots = new();
    public Dictionary<string, TNode> ByPath = new(StringComparer.OrdinalIgnoreCase);
}
