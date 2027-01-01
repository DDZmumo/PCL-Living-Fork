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

public sealed class PackUpdateRuntimeRequest {
    public string Name = null!, BuildFolder = null!, MinecraftFolder = null!, Minecraft = null!;
    public Dictionary<ModLoaders, string> Loaders = null!;
}
public sealed class PackUpdateFlowHost<TPackage, TPlan, TNetFile, TVersion, TInstance, TTask, TCombo, TWorker, TProgress>
    where TPackage : class where TPlan : class where TVersion : ResourceVersionModelData
    where TInstance : class where TTask : class where TCombo : class where TWorker : class where TProgress : class {
    public Func<Applications.LauncherSession> Session = null!;
    public Func<TInstance, Applications.LauncherInstance> CaptureInstance = null!;
    public Func<bool> EnvironmentBusy = null!, HasRunningGame = null!, HasRunningSessions = null!, LaunchLoading = null!;
    public Func<TInstance, bool> IsLocked = null!;
    public Action<string> Hint = null!, HintRed = null!;
    public Func<string, CancellationToken, string?> SelectFile = null!;
    public Func<string, Action<TTask>, TTask> CreateStep = null!;
    public Func<string, TTask, TCombo> CreateCombo = null!;
    public Func<TCombo, string, TWorker> CreateWorker = null!;
    public Func<TWorker, TInstance, Action, bool>? TryStart;
    public Func<TWorker, string, bool> TryAcquire = null!;
    public Action<TWorker, Action> OnStopped = null!;
    public Action<TWorker> StartWorker = null!;
    public Action<TCombo> AddTaskbar = null!, CancelCombo = null!;
    public Func<TInstance, string> Name = null!, VersionFolder = null!, GameRoot = null!;
    public Func<TInstance, McVersion> Version = null!;
    public Func<CancellationToken, string?> InputProjectAddress = null!;
    public Func<string, JToken> Request = null!;
    public Func<JObject, ResourceTypes, TVersion> ParseVersion = null!;
    public Action<string, string> EnsureWithin = null!;
    public Func<ModpackMessage, int> Message = null!;
    public Func<string, TPlan, McVersion, CancellationToken, int> Preview = null!;
    public Func<List<TVersion>, string, string?, CancellationToken, string?> SelectVersionId = null!;
    public Func<string, ResourcePlatforms, ResourceProjectModelData> Project = null!;
    public Action<string> RemoveVersionCache = null!;
    public Func<string, ResourcePlatforms, bool, List<TVersion>> Versions = null!;
    public Func<TVersion, string, string?, ModLoaders, TNetFile> ToUpdateFile = null!;
    public Action<List<TNetFile>, CancellationToken, TProgress?> Download = null!;
    public Func<string> TempFolder = null!;
    public Func<TTask, CancellationToken> Cancellation = null!;
    public Action<TTask, double> SetProgress = null!;
    public Action<TTask, PackUpdateStage, PackUpdateStageState, string?> SetStage = (_, _, _, _) => { };
    public Action<TTask, PackUpdateStage, double?> SetStageProgress = (_, _, _) => { };
    public Func<TTask, double, double, TProgress> Progress = null!;
    public Action<TTask, string> SetOutput = null!;
    public Func<PackUpdateRuntimeRequest, TCombo> CreateRuntime = null!;
    public Func<TCombo, string, TProgress, Action> RuntimeWorkload = null!;
    public Action<TInstance, string, string, CancellationToken> BeforeMinecraftChange = null!;
    public Action<TInstance, string, CancellationToken> CaptureHistory = null!;
    public Action<TInstance> ResetSettings = null!;
    public Func<string, TInstance> LoadInstance = null!;
    public Action<string> Explorer = null!, Info = null!;
}
