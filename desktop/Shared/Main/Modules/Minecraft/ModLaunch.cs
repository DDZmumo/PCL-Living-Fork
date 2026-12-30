using System;
using System.Collections;
using System.Collections.Concurrent;
using global::System.Collections.Generic;
using System.Collections.Generic;
using global::System.Diagnostics;
using System.Diagnostics;
using global::System.IO;
using System.IO;
using System.IO.Compression;
using global::System.Linq;
using System.Linq;
using System.Net;
using global::System.Net.Http;
using System.Net.Http;
using System.Runtime.CompilerServices;
using global::System.Text;
using System.Text;
using global::System.Threading;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using MeloongCore;
using PCLCS.Applications;
using MeloongCore.Extensions;
using MeloongCore.Wpf;
using MeloongCore.Wpf.Extensions;
using Microsoft.VisualBasic;
using Newtonsoft.Json;
using global::Newtonsoft.Json.Linq;
using Newtonsoft.Json.Linq;
using PCLCS;
using LaunchCore = global::PCLCS.LegacyLaunchEngine<global::PCL.ModMinecraft.McInstance, global::PCL.ModMinecraft.McInstance.McInstanceState, global::PCL.ModMinecraft.McInstanceCardType, global::PCL.ModLaunch.McLaunchOptions, global::PCL.ModLaunch.McLoginData, global::PCL.ModLaunch.McLoginServer, global::PCL.ModLaunch.McLoginMs, global::PCL.ModLaunch.McLoginLegacy, global::PCL.ModWatcher.Watcher>;
using LaunchHost = global::PCLCS.LegacyLaunchHost<global::PCL.ModMinecraft.McInstance, global::PCL.ModLaunch.McLaunchOptions, global::PCL.ModLaunch.McLoginData, global::PCL.ModLaunch.McLoginServer, global::PCL.ModLaunch.McLoginMs, global::PCL.ModLaunch.McLoginLegacy, global::PCL.ModWatcher.Watcher>;
using ThrottleDebounce;

namespace PCL
{

    // LF 原字段、嵌套类型及平台调用身份；完整启动／登录／参数／进程业务由 C# 实现维护。
    public static partial class ModLaunch
    {
        public static McLaunchOptions CurrentLaunchOptions { get => LauncherApplicationServices.LaunchOwner.Runtime.Options; set => LauncherApplicationServices.LaunchOwner.Runtime.Options = value; }
        public static ModLoader.LoaderTask<McLaunchOptions, object> McLaunchLoader { get => LauncherApplicationServices.LaunchOwner.Runtime.Task; set => LauncherApplicationServices.LaunchOwner.Runtime.Task = value; }
        public static ModLoader.LoaderCombo<object> McLaunchLoaderReal { get => LauncherApplicationServices.LaunchOwner.Runtime.Operation; set => LauncherApplicationServices.LaunchOwner.Runtime.Operation = value; }
        public static Process McLaunchProcess { get => LauncherApplicationServices.LaunchOwner.Runtime.Process; set => LauncherApplicationServices.LaunchOwner.Runtime.Process = value; }
        public static ModWatcher.Watcher McLaunchWatcher { get => LauncherApplicationServices.LaunchOwner.Runtime.Watcher; set => LauncherApplicationServices.LaunchOwner.Runtime.Watcher = value; }
        public static Java McLaunchJavaSelected { get => LauncherApplicationServices.LaunchOwner.Runtime.Java; set => LauncherApplicationServices.LaunchOwner.Runtime.Java = value; }
        private static string CanceledHint { get => LauncherApplicationServices.LaunchOwner.Runtime.CancellationHint; set => LauncherApplicationServices.LaunchOwner.Runtime.CancellationHint = value; }
        private static string McLaunchArgument { get => LauncherApplicationServices.LaunchOwner.Runtime.Arguments; set => LauncherApplicationServices.LaunchOwner.Runtime.Arguments = value; }
        private static Encoding McLaunchEncoding { get => LauncherApplicationServices.LaunchOwner.Runtime.Encoding; set => LauncherApplicationServices.LaunchOwner.Runtime.Encoding = value; }
        public static ModLoader.LoaderTask<McLoginData, McLoginResult> McLoginLoader { get => LauncherApplicationServices.AccountOwner.Runtime.Login; set => LauncherApplicationServices.AccountOwner.Runtime.Login = value; }
        public static ModLoader.LoaderTask<McLoginMs, McLoginResult> McLoginMsLoader { get => LauncherApplicationServices.AccountOwner.Runtime.Microsoft; set => LauncherApplicationServices.AccountOwner.Runtime.Microsoft = value; }
        public static ModLoader.LoaderTask<McLoginLegacy, McLoginResult> McLoginLegacyLoader { get => LauncherApplicationServices.AccountOwner.Runtime.Offline; set => LauncherApplicationServices.AccountOwner.Runtime.Offline = value; }
        public static ModLoader.LoaderTask<McLoginServer, McLoginResult> McLoginNideLoader { get => LauncherApplicationServices.AccountOwner.Runtime.Nide; set => LauncherApplicationServices.AccountOwner.Runtime.Nide = value; }
        public static ModLoader.LoaderTask<McLoginServer, McLoginResult> McLoginAuthLoader { get => LauncherApplicationServices.AccountOwner.Runtime.Auth; set => LauncherApplicationServices.AccountOwner.Runtime.Auth = value; }
        private static readonly bool ApplicationTasksInitialized = InitializeApplicationTasks();
        static ModLaunch() { _ = ApplicationTasksInitialized; }
        internal static void EnsureApplicationServicesInitialized() { }
        private static bool InitializeApplicationTasks()
        {
            McLaunchLoader = new("Loader Launch", McLaunchStart) { OnStateChanged = loader => McLaunchState((ModLoader.LoaderTask<McLaunchOptions, object>)loader) };
            McLoginLoader = new("登录", McLoginStart, McLoginInput, ThreadPriority.BelowNormal) { ReloadTimeout = 1, ProgressWeight = 15d, Block = false, SharedAcrossCombos = true,
                PreparedInput = () => LauncherApplicationServices.IsLaunchActive() ? CurrentLaunchOptions?.Login : null };
            McLoginMsLoader = new("Loader Login Ms", McLoginMsStart) { ReloadTimeout = 1 };
            McLoginLegacyLoader = new("Loader Login Legacy", McLoginLegacyStart);
            McLoginNideLoader = new("Loader Login Nide", McLoginServerStart) { ReloadTimeout = 1000 * 60 * 10 };
            McLoginAuthLoader = new("Loader Login Auth", McLoginServerStart) { ReloadTimeout = 1000 * 60 * 10 };
            return true;
        }
        private static readonly DesktopLaunchHost Desktop = CreateLaunchHost();
        private static readonly LaunchCore Service = new(Desktop);

        public enum McLoginType
        {
            Legacy = 0,
            Nide = 2,
            Auth = 3,
            Ms = 5
        }
        public struct McLoginResult
        {
            public global::System.String Name;
            public global::System.String Uuid;
            public global::System.String AccessToken;
            public global::System.String Type;
            public global::System.String ClientToken;
            public global::System.String ProfileJson;
        }
        public class McLaunchOptions : global::PCLCS.ILegacyLaunchOptions<global::PCL.ModMinecraft.McInstance>
        {
            /// <summary>
        /// 强制指定在启动后进入的服务器 IP。
        /// 默认值：Nothing。使用版本设置的值。
        /// </summary>
            public global::System.String ServerIp = (global::System.String)null;
            /// <summary>
        /// 将启动脚本保存到该地址，然后取消启动。这同时会改变启动时的提示等。
        /// 默认值：Nothing。不保存。
        /// </summary>
            public global::System.String SaveBatch = (global::System.String)null;
            /// <summary>
        /// 强行指定启动的 MC 版本。
        /// 默认值：Nothing。使用 McInstanceCurrent。
        /// </summary>
            public global::PCL.ModMinecraft.McInstance Instance = (global::PCL.ModMinecraft.McInstance)null;
            /// <summary>
        /// 额外的启动参数。
        /// </summary>
            public global::System.Collections.Generic.List<global::System.String> ExtraGameArgs = new global::System.Collections.Generic.List<global::System.String>();
            public global::System.String QuickPlayWorld = (global::System.String)null;
            internal bool KeepLauncherVisible;
            [Newtonsoft.Json.JsonIgnore] internal McLoginData Login;
            internal string LoginError;
            [Newtonsoft.Json.JsonIgnore] internal MmcLaunchAdmission ManagedAdmission;
            internal bool LaunchDemo;
            internal global::PCL.PersonalOptionsSession PersonalOptions;
            internal global::PCL.QuickPlaySession QuickPlay;
            internal global::System.String EnvironmentPoint;

            internal McLaunchOptions Capture() => new() {
                ServerIp = ServerIp, SaveBatch = SaveBatch, Instance = Instance,
                ExtraGameArgs = ExtraGameArgs is null ? [] : [.. ExtraGameArgs],
                QuickPlayWorld = QuickPlayWorld, KeepLauncherVisible = KeepLauncherVisible
            };

            private string BridgeServerIp
            {
                get
                {
                    return this.ServerIp;
                }
                set
                {
                    this.ServerIp = value;
                }
            }

            string global::PCLCS.ILegacyLaunchOptions<global::PCL.ModMinecraft.McInstance>.ServerIp { get => this.BridgeServerIp; set => this.BridgeServerIp = value; }
            private string BridgeSaveBatch
            {
                get
                {
                    return this.SaveBatch;
                }
                set
                {
                    this.SaveBatch = value;
                }
            }

            string global::PCLCS.ILegacyLaunchOptions<global::PCL.ModMinecraft.McInstance>.SaveBatch { get => this.BridgeSaveBatch; set => this.BridgeSaveBatch = value; }
            private global::PCL.ModMinecraft.McInstance BridgeInstance
            {
                get
                {
                    return this.Instance;
                }
                set
                {
                    this.Instance = value;
                }
            }

            global::PCL.ModMinecraft.McInstance global::PCLCS.ILegacyLaunchOptions<global::PCL.ModMinecraft.McInstance>.Instance { get => this.BridgeInstance; set => this.BridgeInstance = value; }
            private global::System.Collections.Generic.List<global::System.String> BridgeExtraGameArgs
            {
                get
                {
                    return this.ExtraGameArgs;
                }
            }

            global::System.Collections.Generic.List<global::System.String> global::PCLCS.ILegacyLaunchOptions<global::PCL.ModMinecraft.McInstance>.ExtraGameArgs { get => this.BridgeExtraGameArgs; }
            private string BridgeQuickPlayWorld
            {
                get
                {
                    return this.QuickPlayWorld;
                }
                set
                {
                    this.QuickPlayWorld = value;
                }
            }

            string global::PCLCS.ILegacyLaunchOptions<global::PCL.ModMinecraft.McInstance>.QuickPlayWorld { get => this.BridgeQuickPlayWorld; set => this.BridgeQuickPlayWorld = value; }
            private string BridgeEnvironmentPoint
            {
                get
                {
                    return this.EnvironmentPoint;
                }
                set
                {
                    this.EnvironmentPoint = value;
                }
            }

            string global::PCLCS.ILegacyLaunchOptions<global::PCL.ModMinecraft.McInstance>.EnvironmentPoint { get => this.BridgeEnvironmentPoint; set => this.BridgeEnvironmentPoint = value; }
            private global::PCLCS.PersonalOptionsSessionData BridgePersonalOptions
            {
                get
                {
                    return this.PersonalOptions;
                }
                set
                {
                    this.PersonalOptions = (global::PCL.PersonalOptionsSession)value;
                }
            }

            global::PCLCS.PersonalOptionsSessionData global::PCLCS.ILegacyLaunchOptions<global::PCL.ModMinecraft.McInstance>.PersonalOptions { get => this.BridgePersonalOptions; set => this.BridgePersonalOptions = value; }
            private global::PCLCS.QuickPlaySessionData BridgeQuickPlay
            {
                get
                {
                    return this.QuickPlay;
                }
                set
                {
                    this.QuickPlay = (global::PCL.QuickPlaySession)value;
                }
            }

            global::PCLCS.QuickPlaySessionData global::PCLCS.ILegacyLaunchOptions<global::PCL.ModMinecraft.McInstance>.QuickPlay { get => this.BridgeQuickPlay; set => this.BridgeQuickPlay = value; }
        }

        public abstract class McLoginData : global::PCLCS.ILegacyLaunchLoginData
        {
            /// <summary>
        /// 登录方式。
        /// </summary>
            public global::PCL.ModLaunch.McLoginType Type;
            internal readonly long AccountGeneration = LauncherApplicationServices.Session.Accounts.Generation;
            internal AccountRequest LoginAttempt;
            internal CancellationToken ParentCancellation;
            long? ILegacyLaunchLoginData.AccountGeneration => AccountGeneration;
            AccountRequest ILegacyLaunchLoginData.LoginAttempt => LoginAttempt;
            public override global::System.Boolean Equals(global::System.Object obj)
            {
                return obj is McLoginData other && other.Type == Type && other.AccountGeneration == AccountGeneration &&
                    global::PCLCS.LegacyLaunchIdentity.LoginEquals(this, obj);
            }
            private int BridgeTypeCode
            {
                get
                {
                    return (global::System.Int32)this.Type;
                }
            }

            int global::PCLCS.ILegacyLaunchLoginData.TypeCode { get => this.BridgeTypeCode; }
        }

        public class McLoginServer : global::PCL.ModLaunch.McLoginData, global::PCLCS.ILegacyLaunchServerData
        {
            internal SkinSiteCharacter? SkinSite;

            /// <summary>
        /// 登录用户名。
        /// </summary>
            public global::System.String UserName;
            /// <summary>
        /// 登录密码。
        /// </summary>
            public global::System.String Password;
            /// <summary>
        /// 登录服务器基础地址。
        /// </summary>
            public global::System.String BaseUrl;
            /// <summary>
        /// 登录所使用的标识符，目前只可能为 “Auth” 或 “Nide”，用于存储缓存等。
        /// </summary>
            public global::System.String Token;
            /// <summary>
        /// 登录方式的描述字符串，如 “正版”、“统一通行证”。
        /// </summary>
            public global::System.String Description;
            /// <summary>
        /// 是否在本次登录中强制要求玩家重新选择角色，目前仅对 Authlib-Injector 生效。
        /// </summary>
            public global::System.Boolean ForceReselectProfile = false;

            public McLoginServer(global::PCL.ModLaunch.McLoginType Type)
            {
                this.Type = Type;
            }
            public override global::System.Int32 GetHashCode()
            {
                int legacy = global::PCLCS.LegacyLaunchIdentity.ServerHash(this.UserName, this.Password, this.BaseUrl, this.Token, (global::System.Int32)this.Type);
                return SkinSite is null ? legacy : HashCode.Combine(legacy, SkinSite.Profile.Id, SkinSite.Account.AccessToken);
            }


            private string BridgeUserName
            {
                get
                {
                    return this.UserName;
                }
            }

            string global::PCLCS.ILegacyLaunchServerData.UserName { get => this.BridgeUserName; }
            private string BridgePassword
            {
                get
                {
                    return this.Password;
                }
            }

            string global::PCLCS.ILegacyLaunchServerData.Password { get => this.BridgePassword; }
            private string BridgeBaseUrl
            {
                get
                {
                    return this.BaseUrl;
                }
            }

            string global::PCLCS.ILegacyLaunchServerData.BaseUrl { get => this.BridgeBaseUrl; }
            private string BridgeToken
            {
                get
                {
                    return this.Token;
                }
            }

            string global::PCLCS.ILegacyLaunchServerData.Token { get => this.BridgeToken; }
            private string BridgeDescription
            {
                get
                {
                    return this.Description;
                }
            }

            string global::PCLCS.ILegacyLaunchServerData.Description { get => this.BridgeDescription; }
            private bool BridgeForceReselectProfile
            {
                get
                {
                    return this.ForceReselectProfile;
                }
            }

            bool global::PCLCS.ILegacyLaunchServerData.ForceReselectProfile { get => this.BridgeForceReselectProfile; }
        }

        public class McLoginMs : global::PCL.ModLaunch.McLoginData, global::PCLCS.ILegacyLaunchMicrosoftData
        {
            // A cached loader input must not keep an old instance alive.
            internal WeakReference<InstanceLogin.AccountChoice> Picker;
            internal InstanceLogin.AgentSwitch AgentSwitch;
            internal bool SelectProviderOnCommit;
            bool ILegacyLaunchMicrosoftData.SelectProviderOnCommit => SelectProviderOnCommit;
            bool global::PCLCS.ILegacyLaunchMicrosoftData.RequireOriginalProfileOnReauth => !string.IsNullOrEmpty(UserName);

            /// <summary>
        /// 缓存的 OAuth Refresh Token。若没有则为空字符串。
        /// </summary>
            public global::System.String OAuthRefreshToken = "";
            public global::System.String AccessToken = "";
            public global::System.String Uuid = "";
            public global::System.String UserName = "";
            public global::System.String ProfileJson = "";

            public McLoginMs()
            {
                this.Type = global::PCL.ModLaunch.McLoginType.Ms;
            }
            public override global::System.Int32 GetHashCode()
            {
                return global::PCLCS.LegacyLaunchIdentity.MicrosoftHash(this.OAuthRefreshToken, this.UserName);
            }

            private string BridgeOAuthRefreshToken
            {
                get
                {
                    return this.OAuthRefreshToken;
                }
            }

            string global::PCLCS.ILegacyLaunchMicrosoftData.OAuthRefreshToken { get => this.BridgeOAuthRefreshToken; }
            private string BridgeAccessToken
            {
                get
                {
                    return this.AccessToken;
                }
            }

            string global::PCLCS.ILegacyLaunchMicrosoftData.AccessToken { get => this.BridgeAccessToken; }
            private string BridgeUuid
            {
                get
                {
                    return this.Uuid;
                }
            }

            string global::PCLCS.ILegacyLaunchMicrosoftData.Uuid { get => this.BridgeUuid; }
            private string BridgeUserName
            {
                get
                {
                    return this.UserName;
                }
            }

            string global::PCLCS.ILegacyLaunchMicrosoftData.UserName { get => this.BridgeUserName; }
            private string BridgeProfileJson
            {
                get
                {
                    return this.ProfileJson;
                }
            }

            string global::PCLCS.ILegacyLaunchMicrosoftData.ProfileJson { get => this.BridgeProfileJson; }
        }

        public class McLoginLegacy : global::PCL.ModLaunch.McLoginData, global::PCLCS.ILegacyLaunchOfflineData
        {
            // Capture now: reading a live revision in GetHashCode would make
            // both the cached login and the replacement look equally current.
            private readonly int _uuidRevision = global::PCLCS.OfflinePlayerUuid.Revision;
            /// <summary>
        /// 登录用户名。
        /// </summary>
            public global::System.String UserName;
            /// <summary>
        /// 皮肤种类。
        /// </summary>
            public global::System.Int32 SkinType;
            /// <summary>
        /// 若采用正版皮肤，则为该皮肤名。
        /// </summary>
            public global::System.String SkinName;

            public McLoginLegacy()
            {
                this.Type = global::PCL.ModLaunch.McLoginType.Legacy;
            }
            public override global::System.Int32 GetHashCode()
            {
                return global::PCLCS.LegacyLaunchIdentity.OfflineHash(this.UserName, this.SkinType, this.SkinName, (global::System.Int32)this.Type) ^ _uuidRevision;
            }

            private string BridgeUserName
            {
                get
                {
                    return this.UserName;
                }
            }

            string global::PCLCS.ILegacyLaunchOfflineData.UserName { get => this.BridgeUserName; }
            private int BridgeSkinType
            {
                get
                {
                    return this.SkinType;
                }
            }

            int global::PCLCS.ILegacyLaunchOfflineData.SkinType { get => this.BridgeSkinType; }
            private string BridgeSkinName
            {
                get
                {
                    return this.SkinName;
                }
            }

            string global::PCLCS.ILegacyLaunchOfflineData.SkinName { get => this.BridgeSkinName; }
        }

        internal static LaunchLifetime CurrentLifetime {
            get {
                var current = LauncherApplicationServices.LaunchOwner.Runtime.Lifetime;
                return current == LauncherApplicationServices.Session.Launching ? current : null;
            }
        }
        private static LaunchRequest ActiveRequest => CurrentLifetime?.Request;
        internal static LaunchWindow CaptureLaunchWindow() => Service.CaptureWindow();
        internal sealed class DesktopLaunchHost : LaunchHost {
            public Action<Action> Dispatch = null!, DispatchWait = null!;
            public Action RefreshButtons = null!, RefreshPageAfterSwitch = null!, AprilGiveup = null!, RemoveInstanceSelectionPage = null!;
            public Action LoginPage = null!, ClearLaunchLog = null!, LaunchingPage = null!, RefreshLaunching = null!, RefreshRecentVisibility = null!;
            public Action RefreshLoginPage = null!, RefreshRecentWorlds = null!, RefreshKeybindings = null!;
            public Action<string> AppendLog = null!;
            public Func<string, MinecraftLaunchLog> OpenLaunchLog;
            public Func<bool> MusicPause = null!, MusicResume = null!;
            public Action EndProgram = null!, HideLauncher = null!, MinimizeLauncher = null!;
            public Action<string> OpenWebsite = null!;
        }

        private static DesktopLaunchHost CreateLaunchHost()
        {
            var host = new DesktopLaunchHost
            {
                ManagedMmcSteps = (instance, options) => MmcLaunch.CreateSteps(instance, options, java => McLaunchJavaSelected = java),
                Options = new Func<global::PCL.ModLaunch.McLaunchOptions>(() => global::PCL.ModLaunch.CurrentLaunchOptions),
                StoreOptions = new Action<global::PCL.ModLaunch.McLaunchOptions>(Value => global::PCL.ModLaunch.CurrentLaunchOptions = Value),
                SelectedInstance = LauncherApplicationServices.ReadLaunchInstance,
                StoreSelectedInstance = new Action<global::PCL.ModMinecraft.McInstance>(Value => global::PCL.ModMinecraft.McInstanceSelected = Value),
                CreateInstance = new Func<global::System.String, global::PCL.ModMinecraft.McInstance>(Name => new global::PCL.ModMinecraft.McInstance(Name)),
                SelectedFolder = () => ActiveRequest is { } request
                    ? PathUtils.AddSlashSuffix(request.Root.LogicalPath) : ModMinecraft.McFolderSelected,
                SelectedJava = new Func<global::PCLCS.Java>(() => global::PCL.ModLaunch.McLaunchJavaSelected),
                StoreSelectedJava = new Action<global::PCLCS.Java>(Value => global::PCL.ModLaunch.McLaunchJavaSelected = Value),
                Arguments = new Func<global::System.String>(() => global::PCL.ModLaunch.McLaunchArgument),
                StoreArguments = new Action<global::System.String>(Value => global::PCL.ModLaunch.McLaunchArgument = Value),
                CanceledHint = new Func<global::System.String>(() => global::PCL.ModLaunch.CanceledHint),
                StoreCanceledHint = new Action<global::System.String>(Value => global::PCL.ModLaunch.CanceledHint = Value),
                Encoding = new Func<global::System.Text.Encoding>(() => global::PCL.ModLaunch.McLaunchEncoding),
                StoreEncoding = new Action<global::System.Text.Encoding>(Value => global::PCL.ModLaunch.McLaunchEncoding = Value),
                StoreProcess = process => {
                    McLaunchProcess = process;
                    if (process is not null) LauncherApplicationServices.LaunchOwner.Runtime.Lifetime?.Created(process.Id);
                    LauncherRepairService.ProcessStarted(CurrentLaunchOptions, process);
                },
                StoreWatcher = new Action<global::PCL.ModWatcher.Watcher>(Value => global::PCL.ModLaunch.McLaunchWatcher = Value),
                ReadString = new Func<global::System.String, global::PCL.ModMinecraft.McInstance, global::System.String>((Key, Instance) => global::PCL.Settings.Get<string>(Key, Instance: Instance)),
                ReadInteger = (key, instance) => key switch
                {
                    "LoginType" => (int)Settings.Get<McLoginType>(key),
                    "LaunchArgumentVisible" when CurrentLaunchOptions?.KeepLauncherVisible == true => 5,
                    _ => Settings.Get<int>(key, Instance: instance)
                },
                ReadBoolean = new Func<global::System.String, global::PCL.ModMinecraft.McInstance, global::System.Boolean>((Key, Instance) => global::PCL.Settings.Get<bool>(Key, Instance: Instance)),
                WriteSetting = new Action<global::System.String, global::System.Object>((Key, Value) => global::PCL.Settings.Set(Key, Value)),
                ReadIni = new Func<global::System.String, global::System.String, global::System.String, global::System.String>((File, Key, DefaultValue) => global::PCL.ModBase.ReadIni(File, Key, DefaultValue)),
                WriteIni = new Action<global::System.String, global::System.String, global::System.String>((File, Key, Value) => global::PCL.ModBase.WriteIni(File, Key, Value)),
                ClearIniCache = global::PCL.ModBase.IniClearCache,
                AccountSnapshot = new Func<global::System.String, global::System.Collections.Generic.Dictionary<global::System.String, global::System.Object>>(Prefix => global::PCL.Settings.AccountSnapshot(Prefix)),
                SaveMicrosoftSession = new Action<global::System.Collections.Generic.IDictionary<global::System.String, global::System.Object>, global::System.String, global::System.Func<global::System.Boolean>>((Values, PreviousName, Canceled) => global::PCL.Settings.CommitMicrosoftSession(Values, PreviousName, Canceled)),
                UpdateLegacyNames = new Action<global::System.Action<global::System.Collections.Generic.List<global::System.String>>>(Change => global::PCL.Settings.CommitLegacyName(Change)),
                Debug = new Func<global::System.Boolean>(() => global::PCL.ModBase.ModeDebug),
                ResolveAccess = ResolveLaunchAccess,
                IsGbkEncoding = new Func<global::System.Boolean>(() => global::PCL.ModBase.IsGBKEncoding),
                PackEnabled = new Func<global::System.Boolean>(() => global::PCL.ModModpackMode.Enabled),
                CleaningFiles = () => LauncherApplicationServices.Session.IsCleaning,
                LaunchLifetime = () => CurrentLifetime,
                PreparedLoginError = () => CurrentLaunchOptions?.LoginError,
                CancelLaunch = LauncherApplicationServices.CancelLaunch,
                HasRunningMinecraft = new Func<global::System.Boolean>(() => global::PCL.ModWatcher.HasRunningMinecraft),
                PackAllowsInstance = new Func<global::System.String, global::System.Boolean>(Folder => global::PCL.ModModpackMode.AllowsInstance(Folder)),
                WorldBackupsBusy = () => WorldBackups.Service.BusyCount != 0 && WorldBackups.Service.IsBusyAt(LauncherApplicationServices.ReadLaunchInstance()?.PathIndie),
                ModpackUpdating = new Func<global::System.Boolean>(() => global::PCL.ModpackUpdateFlow.IsUpdating),
                InstanceLocked = instance => LauncherApplicationServices.Session.Instances.IsLocked(
                    instance.PathVersion, CurrentLifetime?.Lease),
                PendingChanges = new Func<global::System.String, global::System.Int32>(Folder => global::PCL.ModpackUpdate.Pending(Folder).Count),
                AcquireInstance = (worker, folder) => LauncherApplicationServices.Session.Instances.TryAcquireGroup(
                    worker, true, [folder], CurrentLifetime?.Lease),
                ReleaseInstance = (worker, folder) => LauncherApplicationServices.Session.Instances.Release(worker, folder),
                Dispatch = new Action<global::System.Action>(Work => global::PCL.ModBase.RunInUi(Work)),
                DispatchWait = new Action<global::System.Action>(Work => global::PCL.ModBase.RunInUiWait(Work)),
                NewThread = new Action<global::System.Action, global::System.String>((Work, Name) => global::PCL.ModBase.RunInNewThread(Work, Name)),
                AprilGiveup = new Action(() => global::PCL.ModMain.FrmMain.AprilGiveup()),
                RemoveInstanceSelectionPage = global::PCL.ModLaunch.RemoveInstanceSelectionPage,
                OpenLaunchLog = MinecraftLaunchLogWindow.Open,
                RefreshKeybindings = global::PCL.ModLaunch.RefreshVisibleKeybindings,
                Hint = global::PCL.ModLaunch.PublishLaunchHint,
                Message = global::PCL.ModLaunch.ShowLaunchMessage,
                OpenWebsite = global::PCL.ModBase.OpenWebsite,
                OpenExplorer = new Action<global::System.String>(Address => global::PCL.ModBase.OpenExplorer(Address)),
                CurrentLoginValidation = global::PCL.ModLaunch.CurrentLoginValidation,
                LoginValidation = global::PCL.ModLaunch.ValidateLoginData,
                LoginInput = global::PCL.ModLaunch.ReadLoginInput,
                PresentDeviceChallenge = CreateDevicePrompt,
                ResolveAccountIssue = ShowAccountIssue,
                AccountRequests = () => LauncherApplicationServices.Session.Accounts,
                Request = global::PCL.ModLaunch.SendLaunchRequest,
                OAuthClientId = new Func<global::System.String>(() => global::PCL.ModSecret.OAuthClientId),
                TempFolder = new Func<global::System.String>(() => global::PCL.ModBase.PathTemp),
                PureFolder = new Func<global::System.String>(() => global::PCL.ModBase.PathPure.Value),
                ExecutablePath = new Func<global::System.String>(() => global::PCL.ModBase.PathExe),
                OsDrive = new Func<global::System.String>(() => global::PCL.ModBase.OsDrive),
                VersionDisplay = new Func<global::System.String>(() => global::PCL.ModBase.VersionDisplay),
                VersionCode = new Func<global::System.String>(() => (global::PCL.ModBase.VersionCode).ToString()),
                Dpi = new Func<global::System.Double>(() => global::PCL.ModBase.DPI),
                LauncherSize = global::PCL.ModLaunch.LauncherPixelSize,
                AvailablePhysicalMemory = new Func<global::System.UInt64>(() => global::PCL.LauncherApplicationServices.Memory.AvailablePhysicalMemory),
                IsAdmin = new Func<global::System.Boolean>(() => global::MeloongCore.WindowsUtils.HasAdminRole()),
                SetGpuPreference = global::PCL.ModMain.SetGPUPreference,
                RunAdminTaskDone = new Func<global::System.String, global::System.Boolean>(Arguments => ((global::PCL.ModBase.RunAsAdmin(Arguments)) == (global::System.Int32)(global::PCL.ModBase.ProcessReturnValues.TaskDone))),
                StartProcess = new Func<global::System.Diagnostics.ProcessStartInfo, global::System.Diagnostics.Process>(Info => global::PCL.ModBase.StartProcess(Info)),
                PrepareLocalSkin = LocalSkinLaunchSupport.PrepareNative,
                ArgumentReplace = new Func<global::System.String, global::System.Boolean, global::System.String>((Text, ReplaceTime) => global::PCL.ModMain.ArgumentReplace(Text, ReplaceTime: ReplaceTime)),
                ReadSafeArgumentSetting = Settings.GetSafe,
                ReplaceLaunchArgument = (text, time, request, version, settings) =>
                    ModMain.NativeArguments.ReplaceLaunchArgument(text, time, request, version, settings),
                FilterAccessToken = global::PCL.ModMinecraft.FilterAccessToken,
                FilterUserName = global::PCL.ModMinecraft.FilterUserName,
                Libraries = new Func<global::PCL.ModMinecraft.McInstance, global::System.Boolean, global::System.Collections.Generic.IEnumerable<global::PCLCS.LegacyMinecraftLibrary>>((Instance, MainJar) => global::PCL.ModMinecraft.McLibListGet(Instance, MainJar)),
                JsonRuleCheck = global::PCL.ModMinecraft.McJsonRuleCheck,
                LibrariesForX86 = ModMinecraft.McLibListGetForX86,
                JsonRuleCheckForX86 = ModMinecraft.McJsonRuleCheckForX86,
                PrepareX86Libraries = PrepareX86Libraries,
                AssetsIndexName = global::PCL.ModMinecraft.McAssetsGetIndexName,
                CreateLauncherProfiles = global::PCL.ModMinecraft.McFolderLauncherProfilesJsonCreate,
                SelectJava = new Func<global::PCL.ModMinecraft.McInstance, global::System.Boolean, global::System.Threading.CancellationToken, global::MeloongCore.ProgressProvider, global::PCLCS.Java>((Instance, Fix, Token, Progress) => global::PCL.ModJava.SelectOrDownloadJava(Instance, Fix, Token, Progress)),
                JavaRequirement = new Func<global::PCL.ModMinecraft.McInstance, global::MeloongCore.ValueRange<global::System.Version>>(Instance => global::PCL.ModJava.GetJavaRequirement(Instance).Range),
                LaunchLoader = new Func<global::PCLCS.LegacyLaunchTask<global::PCL.ModLaunch.McLaunchOptions, global::System.Object>>(() => TaskPort(global::PCL.ModLaunch.McLaunchLoader)),
                LoginLoader = new Func<global::PCLCS.LegacyLaunchTask<global::PCL.ModLaunch.McLoginData, global::PCLCS.ILegacyLaunchLoginResult>>(() => LoginPort(global::PCL.ModLaunch.McLoginLoader)),
                MicrosoftLoader = new Func<global::PCLCS.LegacyLaunchTask<global::PCL.ModLaunch.McLoginMs, global::PCLCS.ILegacyLaunchLoginResult>>(() => LoginPort(global::PCL.ModLaunch.McLoginMsLoader)),
                OfflineLoader = new Func<global::PCLCS.LegacyLaunchTask<global::PCL.ModLaunch.McLoginLegacy, global::PCLCS.ILegacyLaunchLoginResult>>(() => LoginPort(global::PCL.ModLaunch.McLoginLegacyLoader)),
                ServerLoader = new Func<global::System.Int32, global::PCLCS.LegacyLaunchTask<global::PCL.ModLaunch.McLoginServer, global::PCLCS.ILegacyLaunchLoginResult>>(Kind => LoginPort(((Kind) == (((global::System.Int32)global::PCL.ModLaunch.McLoginType.Nide))) ? (global::PCL.ModLaunch.McLoginNideLoader) : (global::PCL.ModLaunch.McLoginAuthLoader))),
                ClientFix = global::PCL.ModLaunch.ClientFixStep,
                CreateCombo = global::PCL.ModLaunch.CreateLaunchCombo,
                StoreLaunchOperation = operation => {
                    var loader = McLaunchLoaderReal = (ModLoader.LoaderCombo<object>)operation.Source;
                    CurrentLifetime?.TrackProgress(() => LauncherApplicationServices.ReadTask(loader));
                },
                AddTaskbar = new Action<global::PCLCS.LegacyLaunchOperation>(Operation => global::PCL.ModLoader.LoaderTaskbarAdd((global::PCL.ModLoader.LoaderCombo<global::System.Object>)Operation.Source)),
                DependencyContext = global::PCL.ModLaunch.DependencyContext,
                MemoryOptimize = LauncherApplicationServices.Session.Platform.MemoryOptimizationAvailable
                    ? () => AuxiliaryPageRuntime.Tools.MemoryOptimize(false) : null,
                RandomInteger = global::PCL.ModBase.RandomInteger,
                RecoverWorlds = new Action<global::System.String, global::System.Threading.CancellationToken>((Folder, Token) => global::PCL.WorldBackups.RecoverBeforeLaunch(Folder, Token)),
                PreparePersonal = new Func<global::PCL.ModMinecraft.McInstance, global::PCLCS.PersonalOptionsSessionData>(Instance => global::PCL.PersonalGameSettings.Prepare(Instance)),
                TrackPersonal = new Action<global::PCLCS.PersonalOptionsSessionData, global::System.Diagnostics.Process>((Session, Game) => global::PCL.PersonalGameSettings.Track((global::PCL.PersonalOptionsSession)Session, Game)),
                FinishPersonal = new Action<global::PCLCS.PersonalOptionsSessionData>(Session => global::PCL.PersonalGameSettings.Finish((global::PCL.PersonalOptionsSession)Session)),
                PrepareQuickPlay = new Func<global::PCL.ModMinecraft.McInstance, global::System.String, global::System.Collections.Generic.List<global::System.String>, global::System.Boolean, global::PCLCS.QuickPlaySessionData>((Instance, Identifier, Arguments, SaveBatch) => global::PCL.QuickPlayWorlds.Prepare(Instance, Identifier, Arguments, SaveBatch)),
                TrackQuickPlay = new Action<global::PCLCS.QuickPlaySessionData, global::System.Diagnostics.Process>((Session, Game) => global::PCL.QuickPlayWorlds.Track((global::PCL.QuickPlaySession)Session, Game)),
                FinishQuickPlay = new Action<global::PCLCS.QuickPlaySessionData>(Session => global::PCL.QuickPlayWorlds.Finish((global::PCL.QuickPlaySession)Session)),
                TrackWorlds = new Action<global::PCL.ModMinecraft.McInstance, global::System.Diagnostics.Process>((Instance, Game) => global::PCL.WorldBackups.Track(Instance, Game)),
                CaptureEnvironment = new Func<global::PCL.ModMinecraft.McInstance, global::System.String, global::System.Threading.CancellationToken, global::System.String>((Instance, Reason, Token) => global::PCL.EnvironmentHistory.CaptureAutomatic(Instance, Reason, Token)),
                CreateWatcher = new Func<global::PCLCS.LegacyLaunchTask<global::System.Diagnostics.Process, global::System.Int32>, global::PCL.ModMinecraft.McInstance, global::System.String, global::System.Action<global::System.Diagnostics.Process>, global::System.Action, global::System.String, global::PCL.ModWatcher.Watcher>((Loader, Instance, Title, BeforeMonitor, Stopped, Point) => new global::PCL.ModWatcher.Watcher((global::PCL.ModLoader.LoaderTask<global::System.Diagnostics.Process, global::System.Int32>)Loader.Source, Instance, Title, BeforeMonitor, Stopped, Point, WindowTypeOverride: ActiveRequest?.Window.Mode)),
                WatcherState = new Func<global::PCL.ModWatcher.Watcher, global::System.Int32>(Value => (global::System.Int32)Value.State),
                WaitForWatcherStartup = (value, milliseconds) => (int)value.WaitForStartupState(milliseconds),
                MusicPause = new Func<global::System.Boolean>(() => global::PCL.ModMusic.MusicPause()),
                MusicResume = new Func<global::System.Boolean>(() => global::PCL.ModMusic.MusicResume()),
                EndProgram = new Action(() => global::PCL.ModMain.FrmMain.EndProgram(false)),
                HideLauncher = new Action(() => global::PCL.ModMain.FrmMain.Hidden = true),
                MinimizeLauncher = new Action(() => global::PCL.ModMain.FrmMain.WindowState = global::System.Windows.WindowState.Minimized),
            };
            BindLaunchShell(host);
            host.Notify = notice => HandleLaunchNotice(host, notice);
            host.DebugLog = line => host.Dispatch(() => {
                if (ModWatcher.CanPresent && ModMain.FrmMain is not null) host.AppendLog(line);
            });
            host.DecideDependencies = (report, plan, repeated, token) => {
                var result = DependencyDecision.Required;
                host.DispatchWait(() => {
                    if (token.IsCancellationRequested) return;
                    int choice = ConfirmDependencies(report, plan, repeated);
                    result = DependencyDecision.FromDialog(choice, plan);
                });
                return result;
            };
            host.DependencyManagementRequested = target => host.DispatchWait(() => OpenDependencyMods(target));
            host.PrepareInputs = (instance, options, lifetime) => {
                var input = Service.McLoginInput();
                options.Login = input;
                options.LoginError = input == null ? "请先选择有效的登录账号。" : Service.McLoginAble(input);
                var reference = input switch {
                    McLoginMs ms => new AccountReference(AccountProvider.Microsoft, ms.Uuid),
                    McLoginLegacy offline => new AccountReference(AccountProvider.Offline, offline.UserName),
                    McLoginServer auth => new AccountReference(AccountProvider.Auth, auth.SkinSite?.Profile.Id),
                    _ => new AccountReference(AccountProvider.Nide, null)
                };
                if (instance.Config.ContextStamp.Kind == MmcConfigurationContextKind.Managed) {
                    try {
                        options.ManagedAdmission = MmcLaunchPreferences.CaptureAdmission(instance, options, lifetime, reference);
                    } catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
                        UnauthorizedAccessException or ArgumentException or FormatException or OverflowException or JsonException) {
                        // Admission runs before a launch loader exists. Report only the failure category,
                        // never raw instance configuration, user arguments or an authentication value.
                        Logger.Warn("MMC 启动输入校验失败：" + error.GetType().Name);
                        throw new MmcRuntimeLaunchException("MMC_ADMISSION",
                            options.QuickPlayWorld != null && !string.IsNullOrEmpty(options.ServerIp)
                                ? "不能同时指定存档和服务器。" : "无法确认 MMC 实例或启动设置，请检查实例和 Java 配置后重试。");
                    }
                    return;
                }
                var java = ModJava.CapturePreference(instance);
                var server = options.QuickPlayWorld != null ? null :
                    string.IsNullOrEmpty(options.ServerIp) ? host.ReadString("VersionServerEnter", instance) : options.ServerIp;
                if (string.IsNullOrEmpty(server)) server = null;
                lifetime.Capture(Service.CaptureOrdinaryRequest(instance, options, lifetime.Target, reference, java, server));
            };
            return host;
        }

        private static LaunchAccess ResolveLaunchAccess(LegacyLaunchLoginType login) {
            const string buy = "https://www.xbox.com/zh-cn/games/store/minecraft-java-bedrock-edition-for-pc/9nxp44l49shj";
            int count = Settings.Get<int>("SystemLaunchCount");
            void Offer(string message, string title, string confirm, string cancel, string url, string name) {
                var decision = LauncherApplicationServices.Session.GameNotifications.BeginDecision();
                try {
                    Desktop.NewThread(() => {
                        using (decision) {
                            if (ModMain.MyMsgBox(message, title, confirm, cancel) == 1) Desktop.OpenWebsite(url);
                        }
                    }, name);
                } catch { decision.Dispose(); throw; }
            }
            if (ModBase.BuildType == ModBase.BuildTypes.Release &&
                count is 10 or 20 or 40 or 60 or 80 or 100 or 120 or 150 or 200 or 250 or 300 or 350 or 400 or 500 or 600 or 700 or 800 or 900 or 1000 or 1200 or 1400 or 1600 or 1800 or 2000)
                Offer($"PCL 已经为你启动了 {count} 次游戏啦！\r\n如果 PCL 还算好用的话，能不能考虑赞助一下 PCL……\r\n如果没有大家的支持，PCL 很难在免费、无任何广告的情况下维持数年的更新（磕头）……！",
                    count + " 次启动！", "支持 PCL！", "但是我拒绝", "https://meloong.com/afd/a/LTCat", "Donate");
            if (Settings.Get<bool>("HintBuy") || login == LegacyLaunchLoginType.Ms) return LaunchAccess.Proceed;
            if (System.Globalization.CultureInfo.CurrentCulture.Name.StartsWithF("zh") ||
                System.Globalization.CultureInfo.CurrentUICulture.Name.StartsWithF("zh")) {
                if (count is 3 or 8 or 15 or 30 or 50 or 70 or 90 or 110 or 130 or 180 or 220 or 280 or 330 or 380 or 450 or 550 or 660 or 750 or 880 or 950 or 1100 or 1300 or 1500 or 1700 or 1900)
                    Offer($"你已经启动了 {count} 次 Minecraft 啦！\r\n如果觉得 Minecraft 还不错，可以购买正版支持一下，毕竟开发游戏也真的很不容易……不要一直白嫖啦。\r\n\r\n在登录一次正版账号后，就不会再出现这个提示了！",
                        "考虑一下正版？", "支持正版游戏！", "下次一定", buy, "Buy Minecraft");
                return LaunchAccess.Proceed;
            }
            if (login != LegacyLaunchLoginType.Legacy) return LaunchAccess.Proceed;
            using var decision = LauncherApplicationServices.Session.GameNotifications.BeginDecision();
            int choice = ModMain.MyMsgBox(LauncherText.Get("你必须先登录正版账号，才能进行离线登录！"), LauncherText.Get("正版验证"),
                LauncherText.Get("购买正版"), LauncherText.Get("试玩"), LauncherText.Get("返回"), Button1Action: () => Desktop.OpenWebsite(buy));
            if (choice != 2) return LaunchAccess.Cancel;
            PublishLaunchHint(LauncherText.Get("游戏将以试玩模式启动！"), LegacyLaunchHint.Red);
            // This is the one access decision made after the immutable launch request.
            if (CurrentLaunchOptions is { } options) options.LaunchDemo = true;
            return LaunchAccess.Demo;
        }

        private static void HandleLaunchNotice(DesktopLaunchHost host, LaunchNotice notice) {
            switch (notice) {
                case LaunchNotice.TargetSelected: host.RefreshButtons(); host.RefreshPageAfterSwitch(); break;
                case LaunchNotice.Admitted: host.AprilGiveup(); host.RemoveInstanceSelectionPage(); break;
                case LaunchNotice.Progress:
                    if (ModWatcher.CanPresent) host.RefreshLaunching();
                    break;
                case LaunchNotice.AccountUpdated:
                    host.Dispatch(() => { if (ModWatcher.CanPresent) host.RefreshLoginPage(); });
                    break;
                case LaunchNotice.GameStopped:
                    host.Dispatch(() => {
                        if (!ModWatcher.CanPresent) return;
                        host.RefreshRecentWorlds();
                        host.RefreshKeybindings();
                    });
                    break;
                case LaunchNotice.GameReady:
                    int visibility = host.ReadInteger("LaunchArgumentVisible", null);
                    McLaunchLog("启动器可见性：" + visibility);
                    if (CurrentLifetime is { } game)
                        LauncherApplicationServices.Session.GameNotifications.Post(new GameNotice.Ready(game.SessionId, visibility));
                    else host.Dispatch(() => PresentGameReady(visibility));
                    break;
            }
        }

        internal static void RefreshGameKeybindings() => Desktop.RefreshKeybindings();

        internal static void PresentGameReady(int visibility) {
            if (Desktop.ReadBoolean("UiMusicStop", null)) Desktop.MusicPause();
            else if (Desktop.ReadBoolean("UiMusicStart", null)) Desktop.MusicResume();
            switch (visibility) {
                case 0: Desktop.EndProgram(); break;
                case 2: case 3: Desktop.HideLauncher(); break;
                case 4: Desktop.MinimizeLauncher(); break;
            }
        }

        private static void FillPort(global::PCLCS.LegacyLaunchTaskPort Port, global::PCL.ModLoader.LoaderBase Raw, global::System.Func<global::System.Boolean> ForceRestarting = null, global::System.Func<global::System.Boolean> Canceled = null, global::System.Func<global::System.Threading.Thread, global::System.Boolean> CanceledWithThread = null)
        {
            Port.Source = Raw;
            Port.ReadState = new Func<global::PCLCS.LegacyLaunchState>(() => ((global::PCLCS.LegacyLaunchState)(((global::System.Int32)Raw.State))));
            Port.WriteState = new Action<global::PCLCS.LegacyLaunchState>(Value => Raw.State = ((global::PCL.ModBase.LoadState)(((global::System.Int32)Value))));
            Port.ReadError = new Func<global::System.Exception>(() => Raw.Error);
            Port.ReadCanceled = (Canceled) ?? (() => (Raw.State == global::PCL.ModBase.LoadState.Canceled));
            Port.ReadForceRestarting = (ForceRestarting) ?? (() => false);
            Port.CanceledWithThread = (CanceledWithThread) ?? (Worker => (Raw.State == global::PCL.ModBase.LoadState.Canceled));
            Port.ReadProgress = new Func<global::System.Double>(() => Raw.Progress);
            Port.WriteProgress = new Action<global::System.Double>(Value => Raw.Progress = Value);
            Port.CreateCancellationToken = new Func<global::System.Threading.CancellationToken>(() => Raw.CreateCancellationToken());
            Port.CreateSyncProgressProvider = new Func<global::MeloongCore.ProgressProvider>(() => Raw.CreateSyncProgressProvider());
            Port.Cancel = new Action(() => Raw.Cancel());
            Port.CancelParent = new Action(() => Raw.Parent.Cancel());
        }
        private static global::PCLCS.LegacyLaunchTask<TInput, TOutput> TaskPort<TInput, TOutput>(global::PCL.ModLoader.LoaderTask<TInput, TOutput> Raw)
        {
            var Port = new global::PCLCS.LegacyLaunchTask<TInput, TOutput>()
            {
                ReadInput = new Func<TInput>(() => Raw.Input),
                ReadOutput = new Func<TOutput>(() => Raw.Output),
                WriteOutput = new Action<TOutput>(Value => Raw.Output = Value),
                StartWithInput = new Action<TInput, global::System.Boolean>((Input, Force) => Raw.Start(Input, Force)),
                Wait = new Action<TInput, global::PCLCS.LegacyLaunchTaskPort, global::System.Boolean, global::System.Threading.CancellationToken, global::MeloongCore.ProgressProvider>((Input, ProgressSource, Force, Token, Progress) => Raw.WaitForExit(Input, ProgressSource is null ? (global::PCL.ModLoader.LoaderBase)(null) : (((global::PCL.ModLoader.LoaderBase)ProgressSource.Source)), Force, Token, Progress))
            };
            global::PCL.ModLaunch.FillPort(Port, Raw, () => Raw.IsForceRestarting, () => Raw.IsCanceled, Worker => Raw.IsCanceledWithThread(Worker));
            return Port;
        }
        private static global::PCLCS.LegacyLaunchTask<TInput, global::PCLCS.ILegacyLaunchLoginResult> LoginPort<TInput>(global::PCL.ModLoader.LoaderTask<TInput, global::PCL.ModLaunch.McLoginResult> Raw)
        {
            var Result = new global::PCLCS.LegacyLaunchLoginResultPort()
            {
                ReadName = new Func<global::System.String>(() => Raw.Output.Name),
                WriteName = new Action<global::System.String>(Value => Raw.Output.Name = Value),
                ReadUuid = new Func<global::System.String>(() => Raw.Output.Uuid),
                WriteUuid = new Action<global::System.String>(Value => Raw.Output.Uuid = Value),
                ReadAccessToken = new Func<global::System.String>(() => Raw.Output.AccessToken),
                WriteAccessToken = new Action<global::System.String>(Value => Raw.Output.AccessToken = Value),
                ReadType = new Func<global::System.String>(() => Raw.Output.Type),
                WriteType = new Action<global::System.String>(Value => Raw.Output.Type = Value),
                ReadClientToken = new Func<global::System.String>(() => Raw.Output.ClientToken),
                WriteClientToken = new Action<global::System.String>(Value => Raw.Output.ClientToken = Value),
                ReadProfileJson = new Func<global::System.String>(() => Raw.Output.ProfileJson),
                WriteProfileJson = new Action<global::System.String>(Value => Raw.Output.ProfileJson = Value)
            };
            var Port = new global::PCLCS.LegacyLaunchTask<TInput, global::PCLCS.ILegacyLaunchLoginResult>()
            {
                ReadInput = new Func<TInput>(() => Raw.Input),
                ReadOutput = new Func<global::PCLCS.ILegacyLaunchLoginResult>(() => Result),
                WriteOutput = new Action<global::PCLCS.ILegacyLaunchLoginResult>(Value => Raw.Output = new global::PCL.ModLaunch.McLoginResult()
                {
                    Name = Value.Name,
                    Uuid = Value.Uuid,
                    AccessToken = Value.AccessToken,
                    Type = Value.Type,
                    ClientToken = Value.ClientToken,
                    ProfileJson = Value.ProfileJson
                }),
                StartWithInput = new Action<TInput, global::System.Boolean>((Input, Force) => Raw.Start(Input, Force)),
                Wait = new Action<TInput, global::PCLCS.LegacyLaunchTaskPort, global::System.Boolean, global::System.Threading.CancellationToken, global::MeloongCore.ProgressProvider>((Input, ProgressSource, Force, Token, Progress) => Raw.WaitForExit(Input, ProgressSource is null ? (global::PCL.ModLoader.LoaderBase)(null) : (((global::PCL.ModLoader.LoaderBase)ProgressSource.Source)), Force, Token, Progress))
            };
            global::PCL.ModLaunch.FillPort(Port, Raw, () => Raw.IsForceRestarting, () => Raw.IsCanceled, Worker => Raw.IsCanceledWithThread(Worker));
            return Port;
        }
        private static global::PCLCS.LegacyLaunchOperation OperationPort<TInput>(global::PCL.ModLoader.LoaderCombo<TInput> Raw)
        {
            var Port = new global::PCLCS.LegacyLaunchOperation() { Start = new Action(() => Raw.Start()), WaitForProgressTick = Raw.WaitForProgressTick };
            global::PCL.ModLaunch.FillPort(Port, Raw);
            return Port;
        }
        private static void PrepareX86Libraries(ModMinecraft.McInstance instance, System.Threading.CancellationToken token)
        {
            var checkedByClientFix = ModMinecraft.McLibListGet(instance, false).Select(library => library.LocalPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var extra = ModMinecraft.McLibListGetForX86(instance, false)
                .Where(library => !checkedByClientFix.Contains(library.LocalPath)).ToList();
            if (extra.Count == 0) return;
            token.ThrowIfCancellationRequested();
            var download = new ModNet.LoaderDownload("补全 32 位 Java 支持库", ModMinecraft.McLibNetFilesFromTokens(extra));
            try { download.WaitForExit(c: token); }
            finally { download.Cancel(); }
        }

        private static global::PCLCS.LegacyLaunchStep ClientFixStep(global::PCL.ModMinecraft.McInstance Instance)
        {
            return new global::PCLCS.LegacyLaunchExistingStep() { Name = "补全文件", Task = OperationPort(new global::PCL.ModLoader.LoaderCombo<global::System.String>("补全文件", (global::System.Collections.Generic.IEnumerable<global::PCL.ModLoader.LoaderBase>)global::PCL.ModDownload.DlClientFix(Instance, false, true))), PreserveMetadata = false };
        }
        private static global::PCLCS.LegacyLaunchOperation CreateLaunchCombo(global::System.String Name, global::System.Collections.Generic.IList<global::PCLCS.LegacyLaunchStep> Steps)
        {
            var Children = new global::System.Collections.Generic.List<global::PCL.ModLoader.LoaderBase>();
            foreach (var Step in Steps)
            {
                global::PCL.ModLoader.LoaderBase Raw;
                if (Step is global::PCLCS.LegacyLaunchExistingStep)
                {
                    Raw = (global::PCL.ModLoader.LoaderBase)((global::PCLCS.LegacyLaunchExistingStep)Step).Task.Source;
                    if (((global::PCLCS.LegacyLaunchExistingStep)Step).PreserveMetadata)
                    {
                        Children.Add(Raw);
                        continue;
                    }
                }
                else if (Step is global::PCLCS.LegacyLaunchIntStep)
                {
                    var Work = ((global::PCLCS.LegacyLaunchIntStep)Step).Work;
                    Raw = new global::PCL.ModLoader.LoaderTask<global::System.Int32, global::System.Int32>(Step.Name, Task => Work(TaskPort(Task))) { InterruptOnCancel = Step.InterruptOnCancel };
                }
                else if (Step is global::PCLCS.LegacyLaunchStringStep)
                {
                    var Work = ((global::PCLCS.LegacyLaunchStringStep)Step).Work;
                    Raw = new global::PCL.ModLoader.LoaderTask<global::System.String, global::System.Int32>(Step.Name, Task => Work(TaskPort(Task))) { InterruptOnCancel = Step.InterruptOnCancel };
                }
                else if (Step is global::PCLCS.LegacyLaunchProcessStep)
                {
                    var Work = ((global::PCLCS.LegacyLaunchProcessStep)Step).Work;
                    Raw = new global::PCL.ModLoader.LoaderTask<global::System.Int32, global::System.Diagnostics.Process>(Step.Name, Task => Work(TaskPort(Task))) { InterruptOnCancel = Step.InterruptOnCancel };
                }
                else if (Step is global::PCLCS.LegacyLaunchWaitStep)
                {
                    var Work = ((global::PCLCS.LegacyLaunchWaitStep)Step).Work;
                    Raw = new global::PCL.ModLoader.LoaderTask<global::System.Diagnostics.Process, global::System.Int32>(Step.Name, Task => Work(TaskPort(Task))) { InterruptOnCancel = Step.InterruptOnCancel };
                }
                else
                {
                    throw new global::System.InvalidOperationException("未知启动步骤类型：" + Step.GetType().FullName);
                }
                Raw.ProgressWeight = Step.ProgressWeight;
                Raw.Block = Step.Block;
                Raw.Show = Step.Show;
                Children.Add(Raw);
            }
            return OperationPort(new global::PCL.ModLoader.LoaderCombo<global::System.Object>(Name, (global::System.Collections.Generic.IEnumerable<global::PCL.ModLoader.LoaderBase>)Children) { Show = false });
        }

        private static void RemoveInstanceSelectionPage()
        {
            global::PCL.ModMain.FrmMain.PageStack = global::PCL.ModMain.FrmMain.PageStack.Where(Page => (Page.Page != global::PCL.FormMain.PageType.InstanceSelect)).ToList();
        }
        private static void PublishLaunchHint(string text, LegacyLaunchHint kind) {
            if (CurrentLifetime?.IsWatchingGame == true || !ModWatcher.CanPresent)
                LauncherApplicationServices.Session.GameNotifications.Post(new GameNotice.Hint(text, kind));
            else PresentLaunchHint(text, kind);
        }
        internal static void PresentLaunchHint(string Text, LegacyLaunchHint Kind)
        {
            switch (Kind)
            {
                case global::PCLCS.LegacyLaunchHint.Red:
                    {
                        global::PCL.ModMain.Hint(Text, global::PCL.ModMain.HintType.Red);
                        break;
                    }
                case global::PCLCS.LegacyLaunchHint.Green:
                    {
                        global::PCL.ModMain.Hint(Text, global::PCL.ModMain.HintType.Green);
                        break;
                    }
                case global::PCLCS.LegacyLaunchHint.Blue:
                    {
                        global::PCL.ModMain.Hint(Text, global::PCL.ModMain.HintType.Blue);
                        break;
                    }

                default:
                    {
                        global::PCL.ModMain.Hint(Text);
                        break;
                    }
            }
        }
        private static global::System.Int32 ShowLaunchMessage(global::PCLCS.LegacyLaunchMessage Message)
        {
            return global::PCL.ModMain.MyMsgBox(Message.Text, Message.Title, Message.Button1, Message.Button2, Message.Button3, IsWarn: Message.IsWarn, HighLight: Message.HighLight, ForceWait: Message.ForceWait, Button1Action: Message.Button1Action, Button2Action: Message.Button2Action, Button3Action: Message.Button3Action);
        }
        internal static bool ShowAccountIssue(MicrosoftAccountIssue issue)
        {
            if (issue == MicrosoftAccountIssue.PasswordRequired)
                return ModMain.MyMsgBox("请在登录时选择 “其他登录方法”，然后选择 “使用我的密码”。\r\n如果没有该选项，请选择 “设置密码”，设置完毕后再登录。",
                    "需要使用密码登录", "重新登录", "设置密码", LauncherText.Get("取消"),
                    Button2Action: () => ModBase.OpenWebsite("https://account.live.com/password/Change")) == 1;
            var (text, action, url) = issue switch {
                MicrosoftAccountIssue.RegisterXbox => ("你尚未注册 Xbox 账户，请在注册后再登录。", "注册", "https://signup.live.com/signup"),
                MicrosoftAccountIssue.Entitlement => ("你尚未购买正版 Minecraft，或者 Xbox Game Pass 已到期。", "购买 Minecraft",
                    "https://www.xbox.com/zh-cn/games/store/minecraft-java-bedrock-edition-for-pc/9nxp44l49shj"),
                MicrosoftAccountIssue.CreateProfile => ("请先创建 Minecraft 玩家档案，然后再重新登录。", "创建档案",
                    "https://www.minecraft.net/zh-hans/msaprofile/mygames/editprofile"),
                MicrosoftAccountIssue.XboxDenied => ("Xbox 拒绝了此次登录，请检查账号状态。", null, null),
                MicrosoftAccountIssue.XboxRegion => ("当前地区无法使用 Xbox 登录服务，请核对账号地区和服务可用范围。", null, null),
                MicrosoftAccountIssue.XboxFamily => ("Xbox 登录受年龄或家庭设置限制。请核对账号资料，儿童账号可请家庭组织者确认权限。", null, null),
                MicrosoftAccountIssue.Suspended => ("该账号似乎已被微软封禁，无法登录。", null, null),
                _ => ("此账号的登录受到限制，请前往 Microsoft 账号页面检查安全状态。", null, null)
            };
            void Show() {
                if (url == null) ModMain.MyMsgBox(LauncherText.Get(text), LauncherText.Get("登录失败"), LauncherText.Get("我知道了"), IsWarn: true);
                else if (ModMain.MyMsgBox(LauncherText.Get(text), LauncherText.Get(issue == MicrosoftAccountIssue.RegisterXbox ? "登录提示" : "登录失败"),
                    LauncherText.Get(action), LauncherText.Get("取消")) == 1) ModBase.OpenWebsite(url);
            }
            Show();
            return false;
        }

        internal static void CreateDevicePrompt(MicrosoftDeviceChallenge challenge)
        {
            var message = new ModMain.MyMsgBoxConverter { Content = challenge, ForceWait = true, Type = ModMain.MyMsgBoxType.Login };
            challenge.WhenClosed(success => ModBase.RunInUi(() => {
                if (message.IsExited) return;
                // The dialog watches the same challenge. Pending requests have no
                // presenter yet and must be retired without opening a browser.
                if (message.Button3Action is { } close) {
                    if (!success) close();
                    return;
                }
                message.Result = success ? true : new OperationCanceledException();
                message.IsExited = true;
            }));
            ModMain.WaitingMyMsgBox.Enqueue(message);
        }
        private static global::System.String SendLaunchRequest(global::PCLCS.LegacyLaunchRequest Request)
        {
            if (Request.Kind == LegacyLaunchRequestKind.MicrosoftLogin)
                return ModNet.SendMicrosoftLogin(Request);
            if ((Request.Kind == global::PCLCS.LegacyLaunchRequestKind.Multiple))
            {
                return global::PCL.ModNet.NetRequestByClientMultiple(Request.Url, Request.Method, ThreadCount: Request.ThreadCount.GetValueOrDefault(3), Content: Request.Content, ContentType: Request.ContentType, Headers: Request.Headers, RequireJson: Request.RequireJson, Encoding: Request.Encoding);
            }
            return global::PCL.ModNet.NetRequestByClientRetry(Request.Url, Request.Method, Content: Request.Content, ContentType: Request.ContentType, Headers: Request.Headers, RequireJson: Request.RequireJson, Encoding: Request.Encoding);
        }
        private static global::PCLCS.LegacyLaunchDependencyContext DependencyContext(global::PCL.ModMinecraft.McInstance Instance, global::System.String JavaVersion, global::System.String ModsFolder)
        {
            var Context = global::PCL.ModDependencyInspector.ContextForInstance(Instance, JavaVersion);
            return new global::PCLCS.LegacyLaunchDependencyContext() { Inspect = Token =>
            {
                var origin = PackDependencyOrigin.Read(Instance.PathVersion, Instance.PathIndie, ModModpackMode.Enabled,
                    ModpackUpdate.ReadManifest, ModpackUpdate.DigestForInspection, Token);
                // A pack's content hash can change without a size/mtime change. Its graph
                // must describe the same actual files as the fresh provenance snapshot.
                var report = origin.IsPack ? ModDependencyInspector.ScanRaw(ModsFolder, Context, Token, true) :
                    ModDependencyInspector.Inspect(ModsFolder, Context, Token);
                report.PackOrigin = origin;
                if (!origin.IsPack || origin.Files.Any(file => file.LocalRelative is not null && origin.ChangedForLaunch(file)))
                    ModDependencyOnline.Enrich(report, ModsFolder, Token, new ModDependencyOnline.LookupOptions {
                        ComparePlatformDependencies = true, MaxSearchFiles = 0, MaxFiles = 512
                    });
                Token.ThrowIfCancellationRequested();
                return LaunchDependencyCheck.ForInstance(Instance, DependencyReport(ModsFolder, report, Token));
            } };
        }
        private static global::PCLCS.LegacyLaunchDependencyReport DependencyReport(global::System.String Folder, global::PCL.ModDependencyInspector.InspectionReport Report, CancellationToken token)
        {
            global::PCL.ModBase.RunInUi(() => global::PCL.ModMain.FrmInstanceMod?.ApplyLoaderWarnings());
            var shown = ModDependencyInspector.ProjectLaunchReport(Report, token);
            bool NeedsAttention() => (shown.PackLaunchProjected ? shown.Issues.Count > 0 || shown.Notices.Count > 0 : shown.HasErrors) ||
                shown.PlatformReviewNotes().Count > 0;
            // A partial platform lookup must not start a second network budget
            // when there is no actionable local issue or verified project match.
            bool NeedsPlan() => (!shown.PackLaunchProjected && (!shown.PlatformLookupLimited ||
                shown.Issues.Any(issue => issue.KindValue == PCLCS.ModDependencyIssueKind.MissingRequired))) || NeedsAttention();
            ModDependencyAutoFill.Plan EmptyPlan() => new() { Root = Folder, Report = Report };
            ModDependencyAutoFill.Plan AutoFill(CancellationToken cancellation)
            {
                if (Report.PackOrigin is { IsPack: true } origin) {
                    var missing = ModDependencyAutoFill.Service.PrepareMissingArchives(Folder, Report, cancellation,
                        file => EnvironmentHistory.Service.FindArchiveObject(origin.VersionFolder, file.ExpectedHash));
                    if (missing != null) return missing;
                }
                if (!NeedsPlan()) return EmptyPlan();
                var restore = ModDependencyAutoFill.Service.PrepareLaunchRestore(Folder, Report, shown, cancellation);
                if (restore != null) return restore;
                var disable = ModDependencyAutoFill.Service.PrepareDisable(Folder, Report, shown, cancellation);
                if (disable != null) return disable;
                var plan = ModDependencyAutoFill.BuildPlan(Folder, Report, cancellation);
                return ModDependencyInspector.CanOfferLaunchRepair(Report, shown, plan) ? plan : EmptyPlan();
            }
            return new global::PCLCS.LegacyLaunchDependencyReport()
            {
                Source = shown,
                ReadDetails = shown.LaunchLogDetails,
                ReadHasErrors = () => shown.HasErrors,
                ReadNeedsAttention = NeedsAttention,
                WasAccepted = new Func<global::System.Boolean>(() => global::PCL.LaunchDependencyCheck.WasAccepted(Folder, Report)),
                Accept = new Action(() => global::PCL.LaunchDependencyCheck.Accept(Folder, Report)),
                BuildAutoFill = Token => DependencyPlan(AutoFill(Token)),
                BuildActivation = Token => {
                    var plan = NeedsPlan() ? (ModDependencyAutoFill.Service.PrepareLaunchRestore(Folder, Report, shown, Token)
                        ?? ModDependencyAutoFill.Service.PrepareDisable(Folder, Report, shown, Token)
                        ?? ModDependencyActivation.Prepare(Folder, Report, Token)) : EmptyPlan();
                    if (plan.Enables.Count == 0 && plan.DisableOptions.Count == 0)
                        plan.Notes.Add("启动选项中的自动补全依赖已关闭，本次仅检查本地是否有可启用的前置。");
                    return DependencyPlan(plan);
                }
            };
        }
        private static global::PCLCS.LegacyLaunchDependencyPlan DependencyPlan(global::PCL.ModDependencyAutoFill.Plan Plan)
        {
            return new global::PCLCS.LegacyLaunchDependencyPlan()
            {
                Source = Plan,
                HasDisableOptions = Plan.DisableOptions.Count > 0,
                ReadDisableAction = () => Plan.SelectedDisable?.Description,
                ReadDisableId = () => Plan.SelectedDisable is { } choice ? "disable:" + choice.Disable : null,
                RepairIds = Plan.Items.Select(item => item.Platform + ":" + item.ProjectId)
                    .Concat(Plan.DisableOptions.Select(item => "disable:" + item.Disable))
                    .Concat(Plan.Restores.Select(item => "restore:" + item.FileName))
                    .Concat(Plan.Enables.Select(item => "enable:" + item.Source)).ToArray(),
                ReadDetails = () => Plan.Restores.Select(item => "补回原包前置 " + item.FileName + "，来源：" + item.SourceLabel)
                    .Concat(Plan.Enables.Select(item => "启用本地前置 " + global::System.IO.Path.GetFileName(item.Source)))
                    .Concat(Plan.Items.Select(item => "补全候选 " + (item.Version?.FileName ?? item.ProjectId) + "，来源：" + item.Platform))
                    .Concat(Plan.DisableOptions.Select(item => "已模拟检查：" + item.Description))
                    .Concat(Plan.LaunchLogNotes())
                    .ToArray(),
                ReadRoot = new Func<global::System.String>(() => Plan.Root),
                ReadActionText = new Func<global::System.String>(() => Plan.ActionText),
                WriteCaption = new Action<global::System.String>(Value => Plan.Caption = Value),
                ReadItemsCount = new Func<global::System.Int32>(() => Plan.Items.Count + Plan.Restores.Count),
                ReadEnablesCount = new Func<global::System.Int32>(() => Plan.Enables.Count),
                ConfirmAuthorReplacement = () => {
                    Plan.AuthorReplacementConfirmed = true;
                    Plan.RestoreConfirmed = Plan.RestoreBaseline;
                    Plan.DisableConfirmed = Plan.SelectedDisable != null;
                },
                Install = new Func<global::System.Threading.CancellationToken, global::System.Int32>(Token => global::PCL.ModDependencyAutoFill.Install(Plan, Token))
            };
        }
        public static global::System.Boolean McLaunchStart(global::PCL.ModLaunch.McLaunchOptions Options = null)
        {
            return LauncherApplicationServices.Launch.Start(Options);
        }
        internal static bool StartFromApplication(McLaunchOptions options) {
            try { return Service.McLaunchStart(options); }
            catch (MmcRuntimeLaunchException error) when (error.Code == "MMC_ADMISSION") {
                PublishLaunchHint(error.Message, LegacyLaunchHint.Red);
                return false;
            }
        }
        internal static PCLCS.MinecraftLaunchLog CurrentLaunchLog => Service.CurrentLaunchLog;
        public static void McLaunchLog(global::System.String Text, global::MeloongCore.LogLevel Level = global::MeloongCore.LogLevel.Info)
        {
            global::PCL.ModLaunch.Service.McLaunchLog(Text, Level);
        }
        private static int deferredLaunchRefresh;
        internal static void ResumeLaunchControls() {
            if (Interlocked.Exchange(ref deferredLaunchRefresh, 0) != 0 && McLaunchLoader is { } loader)
                McLaunchState(loader);
        }
        private static void McLaunchState(global::PCL.ModLoader.LoaderTask<global::PCL.ModLaunch.McLaunchOptions, global::System.Object> Loader)
        {
            if (!ModWatcher.CanPresent) {
                Interlocked.Exchange(ref deferredLaunchRefresh, 1);
                return;
            }
            Desktop.Dispatch(() => { if (ModWatcher.CanPresent) Desktop.RefreshRecentVisibility(); });
            if (Loader.State == ModBase.LoadState.Loading) Desktop.ClearLaunchLog();
            else Desktop.LoginPage();
        }
        private static void McLaunchStart(global::PCL.ModLoader.LoaderTask<global::PCL.ModLaunch.McLaunchOptions, global::System.Object> Loader)
        {
            MinecraftLaunchLog log = null;
            Desktop.DispatchWait(() => {
                Desktop.LaunchingPage();
                if (CurrentLaunchOptions?.SaveBatch != null || LauncherApplicationServices.ReadLaunchInstance() is not { } instance) return;
                try { log = Desktop.OpenLaunchLog?.Invoke(instance.Name); }
                catch (Exception error) { Logger.Warn(error, "打开 Minecraft 启动日志窗口失败"); }
            });
            Service.McLaunchStart(TaskPort(Loader), log);
        }
        private static void McLaunchDependencyCheck(global::PCL.ModLoader.LoaderTask<global::System.Int32, global::System.Int32> Loader)
        {
            global::PCL.ModLaunch.Service.McLaunchDependencyCheck(TaskPort(Loader));
        }
        private static void InstallLaunchDependencies(global::PCL.ModMinecraft.McInstance Instance, global::PCL.ModDependencyAutoFill.Plan Plan, global::System.Threading.CancellationToken Token)
        {
            global::PCL.ModLaunch.Service.InstallLaunchDependencies(Instance, global::PCL.ModLaunch.DependencyPlan(Plan), Token);
        }
        private static void McLaunchMemoryOptimize(global::PCL.ModLoader.LoaderTask<global::System.Int32, global::System.Int32> Loader)
        {
            global::PCL.ModLaunch.Service.McLaunchMemoryOptimize(TaskPort(Loader));
        }
        private static void McLaunchPrecheck()
        {
            global::PCL.ModLaunch.Service.McLaunchPrecheck();
        }
        public static global::System.String McLoginName()
        {
            if (GlassSkinSites.CurrentForLaunch() is { } character) return character.Profile.Name;
            return global::PCL.ModLaunch.Service.McLoginName();
        }
        public static global::System.String McLoginAble()
        {
            return global::PCL.ModLaunch.Service.McLoginAble();
        }
        public static global::System.String McLoginAble(global::PCL.ModLaunch.McLoginData LoginData)
        {
            return global::PCL.ModLaunch.Service.McLoginAble(LoginData);
        }
        public static global::PCL.ModLaunch.McLoginData McLoginInput()
        {
            return global::PCL.ModLaunch.Service.McLoginInput();
        }
        private static void McLoginStart(global::PCL.ModLoader.LoaderTask<global::PCL.ModLaunch.McLoginData, global::PCL.ModLaunch.McLoginResult> Data)
        {
            if (Data.Input != null) Data.Input.ParentCancellation = Data.CreateCancellationToken();
            global::PCL.ModLaunch.Service.McLoginStart(LoginPort(Data));
        }
        private static void McLoginMsStart(global::PCL.ModLoader.LoaderTask<global::PCL.ModLaunch.McLoginMs, global::PCL.ModLaunch.McLoginResult> Data)
        {
            var task = LoginPort(Data);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(Data.CreateCancellationToken(), Data.Input.ParentCancellation);
            task.CreateCancellationToken = () => linked.Token;
            if (Data.Input.AgentSwitch is { } request) {
                var canceled = task.ReadCanceled;
                task.ReadCanceled = () => canceled() || request.IsCanceled;
            }
            if (Data.Input.Picker is { } picker) {
                // The provider checks this predicate again inside the account-store transaction.
                var canceled = task.ReadCanceled;
                task.ReadCanceled = () => canceled() || !picker.TryGetTarget(out var owner) || !ReferenceEquals(owner, InstanceLogin.Picking);
            }
            global::PCL.ModLaunch.Service.McLoginMsStart(task);
        }
        private static void McLoginServerStart(global::PCL.ModLoader.LoaderTask<global::PCL.ModLaunch.McLoginServer, global::PCL.ModLaunch.McLoginResult> Data)
        {
            var task = LoginPort(Data);
            if (Data.Input.SkinSite is { } character) {
                task.Progress = .1;
                // Authentication resumes on a pool thread; cancellation belongs to this loader run.
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Data.CreateCancellationToken(), Data.Input.ParentCancellation);
                Data.Output = GlassSkinSites.LoginForLaunch(character, Data.CaptureCancellationCheck(),
                    generation: Data.Input.AccountGeneration, cancellation: cancellation.Token).GetAwaiter().GetResult();
                task.Progress = .95;
                return;
            }
            throw new ArgumentException("请在账号页选择外置登录角色。");
        }
        private static void McLoginLegacyStart(global::PCL.ModLoader.LoaderTask<global::PCL.ModLaunch.McLoginLegacy, global::PCL.ModLaunch.McLoginResult> Data)
        {
            global::PCL.ModLaunch.Service.McLoginLegacyStart(LoginPort(Data));
        }
        private static (global::System.String OAuthAccessToken, global::System.String OAuthRefreshToken) MsLoginStep1New(global::PCL.ModLoader.LoaderTask<global::PCL.ModLaunch.McLoginMs, global::PCL.ModLaunch.McLoginResult> Data)
        {
            return global::PCL.ModLaunch.Service.MsLoginStep1New(LoginPort(Data));
        }
        private static (global::System.String OAuthAccessToken, global::System.String OAuthRefreshToken) MsLoginStep1Refresh(global::System.String Code)
        {
            return global::PCL.ModLaunch.Service.MsLoginStep1Refresh(Code);
        }
        private static global::System.String MsLoginStep2(global::System.String AccessToken)
        {
            return global::PCL.ModLaunch.Service.MsLoginStep2(AccessToken);
        }
        private static (global::System.String XSTSToken, global::System.String UHS) MsLoginStep3(global::System.String XBLToken)
        {
            return global::PCL.ModLaunch.Service.MsLoginStep3(XBLToken);
        }
        private static (global::System.String AccessToken, global::System.Int32 ExpiresAt) MsLoginStep4((global::System.String XSTSToken, global::System.String UHS) Tokens)
        {
            return global::PCL.ModLaunch.Service.MsLoginStep4(Tokens);
        }
        private static void MsLoginStep5(global::System.String AccessToken)
        {
            global::PCL.ModLaunch.Service.MsLoginStep5(AccessToken);
        }
        private static (global::System.String UUID, global::System.String UserName, global::System.String ProfileJson) MsLoginStep6(global::System.String AccessToken)
        {
            return global::PCL.ModLaunch.Service.MsLoginStep6(AccessToken);
        }
        public static global::System.Object McLoginLegacyUuid(global::System.String Name)
        {
            return global::PCL.ModLaunch.Service.McLoginLegacyUuid(Name);
        }
        private static void McLaunchJava(global::PCL.ModLoader.LoaderTask<global::System.Int32, global::System.Int32> Task)
        {
            global::PCL.ModLaunch.Service.McLaunchJava(TaskPort(Task));
        }
        private static void McLaunchArgumentMain(global::PCL.ModLoader.LoaderTask<global::System.String, global::System.Int32> Loader)
        {
            global::PCL.ModLaunch.Service.McLaunchArgumentMain(TaskPort(Loader));
        }
        private static global::System.Collections.Generic.List<global::System.String> McLaunchArgumentsJVM()
        {
            return global::PCL.ModLaunch.Service.McLaunchArgumentsJVM();
        }
        private static global::System.Collections.Generic.List<global::System.String> McLaunchArgumentsGame()
        {
            return global::PCL.ModLaunch.Service.McLaunchArgumentsGame();
        }
        private static global::System.Collections.Generic.IEnumerable<(global::System.String Key, global::System.String Value)> McLaunchArgumentsReplace(global::System.Collections.Generic.List<global::System.String> Arguments)
        {
            return global::PCL.ModLaunch.Service.McLaunchArgumentsReplace(Arguments);
        }
        private static global::System.Collections.Generic.IEnumerable<global::System.String> SplitJavaArguments(global::System.String Arg)
        {
            return global::PCL.ModLaunch.Service.SplitJavaArguments(Arg);
        }
        private static global::System.Collections.Generic.List<global::System.String> DeduplicateJavaArguments(global::System.Collections.Generic.List<global::System.String> Args, global::System.Boolean IsJVMArgs)
        {
            return global::PCL.ModLaunch.Service.DeduplicateJavaArguments(Args, IsJVMArgs);
        }
        private static void McLaunchNatives(global::PCL.ModLoader.LoaderTask<global::System.Int32, global::System.Int32> Loader)
        {
            global::PCL.ModLaunch.Service.McLaunchNatives(TaskPort(Loader));
        }
        public static global::System.String GetNativesFolder(global::PCL.ModMinecraft.McInstance Instance = null)
        {
            return global::PCL.ModLaunch.Service.GetNativesFolder(Instance);
        }
        private static void McLaunchPrerun()
        {
            global::PCL.ModLaunch.Service.McLaunchPrerun();
        }
        private static void McLaunchCustom(global::PCL.ModLoader.LoaderTask<global::System.Int32, global::System.Int32> Loader)
        {
            global::PCL.ModLaunch.Service.McLaunchCustom(TaskPort(Loader));
        }
        private static void McLaunchRun(global::PCL.ModLoader.LoaderTask<global::System.Int32, global::System.Diagnostics.Process> Loader)
        {
            global::PCL.ModLaunch.Service.McLaunchRun(TaskPort(Loader));
        }
        private static void McLaunchWait(global::PCL.ModLoader.LoaderTask<global::System.Diagnostics.Process, global::System.Int32> Loader)
        {
            global::PCL.ModLaunch.Service.McLaunchWait(TaskPort(Loader));
        }
        private static void McLaunchEnd()
        {
            global::PCL.ModLaunch.Service.McLaunchEnd();
        }

    }
}
