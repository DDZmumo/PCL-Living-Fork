// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Diagnostics;
using PCLCS.Applications;
using PCLLF.Wpf.Shared;
using LaunchOwner = PCLCS.Applications.LaunchApplicationService<PCL.ModLaunch.McLaunchOptions, PCL.ModMinecraft.McInstance, PCL.ModLoader.LoaderTask<PCL.ModLaunch.McLaunchOptions, object>, PCL.ModLoader.LoaderCombo<object>, PCL.ModWatcher.Watcher>;
using AccountOwner = PCLCS.Applications.AccountApplicationService<PCL.ModLaunch.McLoginData, PCL.ModLoader.LoaderTask<PCL.ModLaunch.McLoginData, PCL.ModLaunch.McLoginResult>, PCL.ModLoader.LoaderTask<PCL.ModLaunch.McLoginMs, PCL.ModLaunch.McLoginResult>, PCL.ModLoader.LoaderTask<PCL.ModLaunch.McLoginLegacy, PCL.ModLaunch.McLoginResult>, PCL.ModLoader.LoaderTask<PCL.ModLaunch.McLoginServer, PCL.ModLaunch.McLoginResult>>;

namespace PCL;

/// <summary>The application's composition root. Services own state; legacy modules expose forwarding properties only.</summary>
public static class LauncherApplicationServices {
    private static LauncherSession? session;
    public static LauncherSession Session => System.Threading.LazyInitializer.EnsureInitialized(ref session, () => new LauncherSession(new PCLCS.Platform.WindowsLauncherPlatform()));
    internal static PCLCS.Platform.PhysicalMemorySnapshot Memory => Session.Platform.PhysicalMemory()
        ?? throw new PlatformNotSupportedException("系统内存查询不可用。");
    public static void BindSession(LauncherSession value) {
        ArgumentNullException.ThrowIfNull(value);
        if (System.Threading.Interlocked.CompareExchange(ref session, value, null) is { } existing && existing != value)
            throw new InvalidOperationException("不能替换活动的启动器会话。");
    }
    internal static readonly TaskApplicationService<ModLoader.LoaderBase> TaskOwner = new(ReadTask, task => task.Cancel(),
        () => Session.Tasks, TaskManagerApplicationService.Describe, TaskManagerApplicationService.ReadNetwork);
    internal static TaskManagerApplicationService TaskManager { get; } = new();
    internal static readonly LaunchOwner LaunchOwner = CreateLaunchService();
    internal static readonly AccountOwner AccountOwner = CreateAccountService();
    internal static readonly InstanceSelectionApplicationService<ModMinecraft.McInstance> SelectionOwner = CreateSelectionService();
    private static LaunchOwner CreateLaunchService() => new(new() {
        IsActive = IsLocalLaunchActive,
        CurrentLaunch = () => Session.Launching,
        ReportBusy = () => ModMain.Hint("启动任务尚未结束，请稍后重试。", ModMain.HintType.Red),
        CanStart = CheckLaunchAccount,
        ResolveTarget = options => options?.Instance ?? SelectionOwner.Runtime.Instance,
        CaptureOptions = options => options?.Capture(),
        Reserve = target => SelectionOwner.CanLaunchFromCurrentFolder(target.PathVersion)
            ? Session.TryBeginLaunch(new(target.PathVersion, target.PathIndie)) : null,
        Start = options => ModLaunch.StartFromApplication(options),
        Cancel = CancelLaunch,
        Read = ReadLaunch
    });
    internal static bool IsLaunchAccountPending => LauncherAccountSession.ExternalCharacterSwitchPending || GlassSkinSites.RoleSelectionPending;
    private static bool CheckLaunchAccount() {
        if (Session.Accounts.IsBusy) {
            ModMain.Hint(LauncherText.Get("请等待当前登录完成，或先取消登录。"), ModMain.HintType.Red);
            return false;
        }
        if (InstanceLogin.Picking != null) {
            ModMain.Hint(LauncherText.Get("请先选择账号或返回，再启动游戏。"), ModMain.HintType.Red);
            return false;
        }
        if (!IsLaunchAccountPending) return true;
        string message = LauncherAccountSession.ExternalCharacterSwitchPending
            ? "正在验证皮肤站角色，请稍候。" : "请先在账号页选择皮肤站角色。";
        ModMain.Hint(message, ModMain.HintType.Red);
        return false;
    }
    private static AccountOwner CreateAccountService() => new(new() {
        Read = ReadAccount,
        Validate = input => ModLaunch.McLoginAble(input),
        CanSignIn = () => !Session.IsSwitching && !IsLaunchActive() && !IsAccountOperationActive(),
        ValidateSignIn = input => input is ModLaunch.McLoginMs { UserName: "", OAuthRefreshToken: "" }
            ? "" : ModLaunch.McLoginAble(input),
        TryStart = input => {
            if (input is ModLaunch.McLoginMs microsoft) return ModLaunch.TryStartMicrosoft(microsoft, out _);
            AccountOwner.Runtime.Login.Start(input, IsForceRestart: true);
            return true;
        },
        Cancel = () => {
            if (Session.Accounts.ReadSnapshot() is { Task.WorkloadActive: true } login)
                Session.Accounts.RequestCancellation(login.Generation);
            else {
                AccountOwner.Runtime.Login.Cancel();
                foreach (var task in AccountTasks().Where(IsTaskActive)) task.Cancel();
            }
        },
        SignOut = new() {
            CancelMicrosoft = () => CancelProvider(AccountProvider.Microsoft),
            CancelAuth = () => CancelProvider(AccountProvider.Auth),
            ResetAuthInput = () => AccountOwner.Runtime.Auth.Input = default!,
            DeactivateExternal = () => {
                GlassSkinSites.Deactivate();
                LauncherAccountSession.ApplyExternalSelection();
            },
            Save = values => Settings.SaveAccountGroup(values)
        }
    });
    private static volatile bool selectionBound;
    private static InstanceSelectionApplicationService<ModMinecraft.McInstance> CreateSelectionService() => new(new() {
        Session = () => Session,
        Shell = () => selectionBound ? ShellKind.Modern : null,
        Capture = instance => instance.CaptureSelection(),
        Restore = item => new ModMinecraft.McInstance(item.Path).RestoreSelection(item),
        CanSelect = instance => !IsLaunchActive() && (instance is null || !ModModpackMode.Enabled ||
            (ModModpackMode.AllowsInstance(instance.PathVersion) &&
             PCLCS.PackGuard.CanSelectInstance(Session.Selection.ReadSnapshot().InstancePath, instance.PathVersion))),
        CanChangeFolder = () => !ModModpackMode.Enabled,
        ReadFolder = () => ModMinecraft.McFolderSelected,
        SetFolder = folder => ModMinecraft.SetMcFolder(folder),
        ApplySelection = instance => ModMinecraft.ApplySelectionFromApplication(instance)
    });

    internal static void PrepareSelection(bool switching) {
        selectionBound = true;
        if (switching) InstanceLogin.Selected(SelectionOwner.PrepareHandoff());
    }

    internal static ModMinecraft.McInstance? ResolveSettingsInstance(string? path) {
        var item = Session.Selection.ResolveEditor(path);
        if (item == null || Session.Instances.BlocksNavigation(item.Path) || !ModModpackMode.AllowsInstance(item.Path)) return null;
        try {
            var target = new ModMinecraft.McInstance(item.Path).RestoreSelection(item);
            target.Load();
            return target.State == ModMinecraft.McInstance.McInstanceState.Error ? null : target;
        } catch (System.IO.IOException) { return null; }
    }

    private static readonly ILaunchApplicationService<ModLaunch.McLaunchOptions> launchCommands = WpfApplicationCommands.Launch(LaunchOwner);
    private static readonly IAccountApplicationService<ModLaunch.McLoginData> accountCommands = WpfApplicationCommands.Accounts(AccountOwner);
    private static readonly IInstanceSelectionApplicationService<ModMinecraft.McInstance> selectionCommands = WpfApplicationCommands.Instances(SelectionOwner);

    public static ILaunchApplicationService<ModLaunch.McLaunchOptions> Launch {
        get { ModLaunch.EnsureApplicationServicesInitialized(); return launchCommands; }
    }
    public static IAccountApplicationService<ModLaunch.McLoginData> Accounts {
        get { ModLaunch.EnsureApplicationServicesInitialized(); return accountCommands; }
    }
    public static SkinLibraryApplicationService SkinLibrary { get; } = new();
    public static IInstanceSelectionApplicationService<ModMinecraft.McInstance> Instances {
        get { ModMinecraft.EnsureApplicationServicesInitialized(); return selectionCommands; }
    }
    public static ITaskApplicationService Tasks {
        get { ModLoader.EnsureApplicationServicesInitialized(); return TaskOwner; }
    }

    private static bool IsTaskActive(ModLoader.LoaderBase? task) => task is not null &&
        (task.State == ModBase.LoadState.Loading || task.HasActiveWorkload == true);
    private static bool IsLocalLaunchActive() => IsTaskActive(LaunchOwner.Runtime.Task) || IsTaskActive(LaunchOwner.Runtime.Operation);
    internal static bool IsLaunchActive() => IsLocalLaunchActive() || Session.Launching is { } pending &&
        pending != LaunchOwner.Runtime.Lifetime;
    internal static ModMinecraft.McInstance ReadLaunchInstance() =>
        IsLocalLaunchActive() && LaunchOwner.Runtime.Target is not null ? LaunchOwner.Runtime.Target : ModMinecraft.McInstanceSelected;

    internal static ApplicationTaskSnapshot ReadTask(ModLoader.LoaderBase task) =>
        TaskManagerApplicationService.ReadTask(task);

    private static LaunchApplicationSnapshot ReadLaunch() {
        var pending = Session.Launching;
        var current = pending ?? LaunchOwner.Runtime.Lifetime;
        var live = Session.Games;
        var game = live.FirstOrDefault(item => item.SessionId == current?.SessionId) ??
            (pending is null ? System.Linq.Enumerable.MaxBy(live, item => item.Revision) : null);
        int? processId = game?.ProcessId;
        if (current is null && processId is null) {
            try { if (LaunchOwner.Runtime.Process is not null) processId = LaunchOwner.Runtime.Process.Id; }
            catch (InvalidOperationException) { }
        }
        var task = pending is not null && pending != LaunchOwner.Runtime.Lifetime ? pending.ReadProgress() : null;
        return new(task ?? ReadTask(LaunchOwner.Runtime.Task), pending?.Target.Version ??
            game?.InstancePath ?? LaunchOwner.Runtime.Target?.PathVersion, processId, ModWatcher.HasRunningMinecraft);
    }
    internal static void CancelLaunch() {
        var runtime = LaunchOwner.Runtime;
        LaunchCancellationActions.Cancel(new() {
            HasOperation = () => runtime.Operation is not null,
            CancelOperation = () => runtime.Operation.Cancel(),
            LogCancellation = () => ModLaunch.McLaunchLog("已取消启动"),
            HasWatcher = () => runtime.Lifetime is not null || runtime.Watcher is not null,
            KillWatcher = () => {
                if (runtime.Lifetime is { } launch) Session.StopGame(launch.SessionId);
                else runtime.Watcher.Kill();
            },
            ReadProcess = () => runtime.Process
        });
    }
    private static AccountProvider CurrentProvider() => (AccountProvider)(int)Settings.Get<ModLaunch.McLoginType>("LoginType");
    private static ModLoader.LoaderBase ProviderTask(AccountProvider provider) => provider switch {
        AccountProvider.Microsoft => AccountOwner.Runtime.Microsoft,
        AccountProvider.Auth => AccountOwner.Runtime.Auth,
        AccountProvider.Nide => AccountOwner.Runtime.Nide,
        AccountProvider.Offline => AccountOwner.Runtime.Offline,
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };
    private static ModLoader.LoaderBase[] AccountTasks() => [AccountOwner.Runtime.Login, AccountOwner.Runtime.Microsoft,
        AccountOwner.Runtime.Offline, AccountOwner.Runtime.Nide, AccountOwner.Runtime.Auth];
    private static void CancelProvider(AccountProvider provider) {
        if (Session.Accounts.ReadSnapshot() is { Task.WorkloadActive: true } login && login.Provider == provider)
            Session.Accounts.RequestCancellation(login.Generation);
        else ProviderTask(provider).Cancel();
    }
    internal static bool HasPendingAccountDecision => InstanceLogin.Picking != null || Session.Accounts.HasPendingDecision ||
        GlassSkinSites.RoleSelectionPending || GlassSkinSites.HasPendingConsent ||
        LauncherAccountSession.ExternalCharacterSwitchPending || OnboardingBackend.SignInPending;
    internal static bool IsAccountLoaderActive() => AccountTasks().Any(IsTaskActive);
    internal static bool IsAccountOperationActive() => Session.Accounts.IsBusy || IsAccountLoaderActive() || LauncherAccountSession.ExternalCharacterSwitchPending;
    private static AccountApplicationSnapshot ReadAccount() {
        AccountProvider provider = CurrentProvider();
        var shared = Session.Accounts.ReadSnapshot();
        var task = shared != null && (shared.Task.WorkloadActive == true || shared.Provider == provider)
            ? shared.Task : ReadTask(IsTaskActive(AccountOwner.Runtime.Login) ? AccountOwner.Runtime.Login : ProviderTask(provider));
        if (provider == AccountProvider.Auth) {
            var character = GlassSkinSites.CurrentForLaunch();
            return new(provider, character?.Profile.Name, task, character is not null);
        }
        if (provider == AccountProvider.Microsoft) {
            var cache = Settings.AccountSnapshot("CacheMsV2");
            return new(provider, cache["CacheMsV2Name"] as string, task,
                !string.IsNullOrEmpty(cache["CacheMsV2OAuthRefresh"] as string));
        }
        return new(provider, Settings.Get<string>("LoginLegacyName")?.Split('¨')[0], task, false);
    }
}
