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

/// <summary>原 LF 路径、事务、实例与个人资料服务的类型化边界。</summary>
public sealed class EnvironmentHistoryHost<TInstance> where TInstance : class {
    public Func<string> DataRoot = null!;
    public Func<byte[], string> Hash = null!;
    public Action<string, byte[]> AtomicWrite = null!;
    public Func<string, string, string> Target = null!;
    public Func<string, string> RelativePath = null!, AddSlashSuffix = null!, RemoveExtendedPrefix = null!, SafeName = null!;
    public Func<string, string?> Digest = null!;
    public Action<string> EnsureNoLinks = null!;
    public Action<string, string> EnsureWithin = null!;
    public Func<string, string, bool> IsParentOf = null!, SamePath = null!;
    public Action<string, string, List<Tuple<string, string?, string?>>, CancellationToken, Action<int>?> ApplyTransaction = null!;
    public Action<string, string, List<Tuple<string, string?, string?>>, CancellationToken, Action<double>?, Action<int>?>? ApplyTransactionWithProgress;
    public Func<TInstance, string> VersionPath = null!, GameFolder = null!, VanillaName = null!;
    public Func<TInstance, IEnumerable<string>> LibraryPaths = null!, ModLoaderVersions = null!;
    public Func<TInstance, JObject> JsonObject = null!;
    public Func<TInstance, bool> AutoCleanup = null!;
    public Func<TInstance, int> Retention = null!;
    public Action<string> Info = null!, OpenFolder = null!, Hint = null!;
    public Action<Exception, string> Warn = null!;
}

public sealed record EnvironmentHistoryChoice(string Id, DateTime Created, string Label, bool Healthy, string? Description);
public enum EnvironmentHistoryAction { RecoverInterrupted, Restore, Delete }
public sealed record EnvironmentHistoryApproval(EnvironmentHistoryAction Action, int Count = 0, bool Shared = false, string? Description = null);

public sealed class EnvironmentHistoryWork : Applications.BackupWork { }

/// <summary>Decisions and completion events contain no page state or scheduling callbacks.</summary>
public sealed class EnvironmentHistoryWorkflowHost<TInstance> where TInstance : class {
    public Func<Applications.LauncherSession> Session = null!;
    public Func<TInstance, string> VersionPath = null!, GameFolder = null!, Name = null!;
    public Func<string, bool> HasPending = null!, IsBusy = null!;
    public Func<TInstance, TInstance> RecoverInstance = null!;
    public Func<EnvironmentHistoryApproval, bool> Confirm = null!;
    public Func<IReadOnlyList<EnvironmentHistoryChoice>, string?> SelectPoint = null!;
    public Action<string> HintError = null!;
    public Action NotifyChanged = null!;
    public Action<TInstance> EnvironmentRestored = null!;
    public Func<TInstance, EnvironmentHistoryWork, bool> StartWork = null!;
}

public sealed class RecentEnvironmentHost<TInstance> where TInstance : class {
    public Func<string, string> NormalizeRoot = null!, RelativePath = null!;
    public Action<string> EnsureNoLinks = null!;
    public Action<string, string> EnsureWithin = null!;
    public Func<string, string, string> Target = null!;
    public Func<string, CancellationToken, string> Digest = null!;
    public Func<string?, string, bool> SamePath = null!;
    public Func<TInstance, string> VersionPath = null!, GameRootForInstance = null!;
}
