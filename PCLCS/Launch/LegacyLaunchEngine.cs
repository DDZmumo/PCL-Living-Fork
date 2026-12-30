using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Text.RegularExpressions;
using MeloongCore;
using MeloongCore.Extensions;
using Microsoft.VisualBasic;
using Microsoft.VisualBasic.CompilerServices;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public enum LegacyLaunchLoginType { Legacy = 0, Nide = 2, Auth = 3, Ms = 5 }
public struct LegacyLaunchSize(double width, double height) { public double Width = width, Height = height; }

public sealed partial class LegacyLaunchEngine<TInstance, TState, TCard, TOptions, TData, TServer, TMicrosoft, TOffline, TWatcher>(
    LegacyLaunchHost<TInstance, TOptions, TData, TServer, TMicrosoft, TOffline, TWatcher> host)
    where TInstance : LegacyMcInstance<TInstance, TState, TCard>
    where TState : struct, Enum where TCard : struct, Enum
    where TOptions : class, ILegacyLaunchOptions<TInstance>, new()
    where TData : class, ILegacyLaunchLoginData
    where TServer : TData, ILegacyLaunchServerData where TMicrosoft : TData, ILegacyLaunchMicrosoftData
    where TOffline : TData, ILegacyLaunchOfflineData where TWatcher : class {
    private TOptions CurrentLaunchOptions { get => host.Options(); set => host.StoreOptions(value); }
    private TInstance McInstanceSelected { get => host.SelectedInstance(); set => host.StoreSelectedInstance(value); }
    private Java McLaunchJavaSelected { get => host.SelectedJava(); set => host.StoreSelectedJava(value); }
    private string McLaunchArgument { get => host.Arguments(); set => host.StoreArguments(value); }
    private string CanceledHint { get => host.CanceledHint(); set => host.StoreCanceledHint(value); }
    private Encoding McLaunchEncoding { get => host.Encoding(); set => host.StoreEncoding(value); }
    private LegacyLaunchTask<TOptions, object> McLaunchLoader => host.LaunchLoader();
    private LegacyLaunchTask<TData, ILegacyLaunchLoginResult> McLoginLoader => host.LoginLoader();

    private static long ToUnixTimestampUtc(DateTime time) => Conversions.ToLong((time.ToUniversalTime().Ticks - 621355968000000000L) / 10000000d);
    private string ArgumentReplace(string text, bool ReplaceTime = true) =>
        text.Contains('{') && ActiveRequest is { Ordinary: not null } request && host.ReplaceLaunchArgument != null
            ? host.ReplaceLaunchArgument(text, ReplaceTime, request, McInstanceSelected.Version, request.ArgumentSettings)
            : host.ArgumentReplace(text, ReplaceTime);

    private Applications.LaunchRequest? ActiveRequest => host.LaunchLifetime?.Invoke()?.Request;
    private string? BatchDestination => ActiveRequest is { } request ? request.SaveBatch : CurrentLaunchOptions?.SaveBatch;
    private string PreferredText(TInstance instance, string local, string global) {
        string value = Setting<string>(local, instance);
        return string.IsNullOrEmpty(value) ? Setting<string>(global) ?? "" : value;
    }
    private int GarbageCollector(TInstance instance) {
        int local = Setting<int>("VersionAdvanceGC", instance);
        return local > 0 ? local - 1 : Setting<int>("LaunchAdvanceGC");
    }
    private bool OptimizeMemory(TInstance instance) {
        int mode = Setting<int>("VersionRamOptimize", instance);
        return mode == 1 || mode == 0 && Setting<bool>("LaunchArgumentRam");
    }
    private bool Disabled(TInstance instance, string feature) =>
        Setting<bool>("LaunchAdvanceDisable" + feature) || Setting<bool>("VersionAdvanceDisable" + feature, instance);

    // Read the two settings scopes on the admitting thread. Java, account and
    // time placeholders are expanded only when those runtime values are ready.
    public Applications.LaunchRequest CaptureOrdinaryRequest(TInstance instance, TOptions options,
        Applications.LaunchLocation target, Applications.AccountReference account, Applications.JavaPreference java, string? server) {
        string root = host.SelectedFolder();
        if (!Applications.LauncherSelection.ContainsVersion(root, target.Version) ||
            !Applications.LauncherSelection.SamePath(instance.PathVersion, target.Version))
            throw new IOException("启动设置与目标实例不匹配，请重新选择版本。");
        var preferences = new Applications.OrdinaryLaunchPreferences {
            JvmArguments = PreferredText(instance, "VersionAdvanceJvm", "LaunchAdvanceJvm"),
            GameArguments = PreferredText(instance, "VersionAdvanceGame", "LaunchAdvanceGame"),
            VersionInfo = PreferredText(instance, "VersionArgumentInfo", "LaunchArgumentInfo"),
            Title = PreferredText(instance, "VersionArgumentTitle", "LaunchArgumentTitle"),
            GlobalCommand = (Setting<string>("LaunchAdvanceRun") ?? "", Setting<bool>("LaunchAdvanceRunWait")),
            InstanceCommand = (Setting<string>("VersionAdvanceRun", instance) ?? "", Setting<bool>("VersionAdvanceRunWait", instance)),
            DisableJavaWrapper = Disabled(instance, "JLW"),
            DisableLwjglAgent = Disabled(instance, "LUA"),
            DisableKeybindPatch = Disabled(instance, "KeybindPatch"),
            CheckDependencies = Setting<bool>("LaunchModDependencyCheck"),
            AutoFill = Setting<bool>("LaunchModDependencyAutoFill"),
            OptimizeMemory = OptimizeMemory(instance),
            PreferGpu = Setting<bool>("LaunchAdvanceGraphicCard"),
            DefaultChinese = Setting<bool>("ToolHelpChinese"),
            Priority = Setting<int>("LaunchArgumentPriority")
        };
        // Preserve the safe settings reader's encryption checks. Only placeholders
        // used by the effective templates are queried, once per request.
        var values = System.Collections.Immutable.ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
        foreach (string template in new[] { preferences.JvmArguments, preferences.GameArguments, preferences.Title,
            preferences.VersionInfo, preferences.GlobalCommand.Text, preferences.InstanceCommand.Text }) {
            foreach (Match match in Regex.Matches(template, @"\{setup:([a-zA-Z0-9]+)\}")) {
                string key = match.Groups[1].Value;
                if (values.ContainsKey(key)) continue;
                if (host.ReadSafeArgumentSetting == null) throw new InvalidOperationException("缺少启动设置读取服务。");
                values.Add(key, Conversions.ToString(host.ReadSafeArgumentSetting(key, instance)));
            }
        }
        var runtime = java with {
            GarbageCollector = GarbageCollector(instance),
            NideLogin = account.Provider == Applications.AccountProvider.Nide
        };
        return new(target, root, account, runtime,
            checked((int)Math.Floor(host.RamGb(instance) * 1024d)), CaptureWindow(), options.ExtraGameArgs,
            server, options.QuickPlayWorld, options.SaveBatch) {
            Ordinary = preferences, ArgumentSettings = values.ToImmutable()
        };
    }

    public Applications.LaunchWindow CaptureWindow() {
        int mode = Setting<int>("LaunchArgumentWindowType");
        return ReadWindow(mode) with { Mode = mode };
    }
    private Applications.LaunchWindow ReadWindow(int mode) {
        double dpi = host.Dpi();
        if (dpi <= 0) dpi = 96;
        switch (mode) {
            case 2:
                var size = host.LauncherSize();
                return Applications.LaunchWindow.FromLauncher(size.Width, size.Height, dpi);
            case 3:
                return new(Math.Max(100, Setting<int>("LaunchArgumentWindowWidth")),
                    Math.Max(100, Setting<int>("LaunchArgumentWindowHeight")), dpi);
            default: return new(854, 480, dpi);
        }
    }
    private T Setting<T>(string key, TInstance? Instance = null) {
        object? value;
        if (typeof(T) == typeof(string)) value = host.ReadString(key, Instance);
        else if (typeof(T) == typeof(bool)) value = host.ReadBoolean(key, Instance);
        else if (typeof(T) == typeof(int)) value = host.ReadInteger(key, Instance);
        else if (typeof(T).IsEnum) value = Enum.ToObject(typeof(T), host.ReadInteger(key, Instance));
        else throw new InvalidOperationException("Unsupported launch setting type: " + typeof(T));
        return (T)value!;
    }
    private int MyMsgBox(string Caption, string Title = "提示", string Button1 = "确定", string Button2 = "", string Button3 = "",
                         bool IsWarn = false, bool HighLight = true, bool ForceWait = false,
                         Action? Button1Action = null, Action? Button2Action = null, Action? Button3Action = null) => host.Message(new LegacyLaunchMessage {
        Text = Caption, Title = Title, Button1 = Button1, Button2 = Button2, Button3 = Button3,
        IsWarn = IsWarn, HighLight = HighLight, ForceWait = ForceWait,
        Button1Action = Button1Action, Button2Action = Button2Action, Button3Action = Button3Action
    });
    private string SendRequest(string Url, HttpMethod? Method = null, object? Content = null, string? ContentType = null,
                           string[,]? Headers = null, bool RequireJson = false, Encoding? Encoding = null, int? ThreadCount = null) =>
        host.Request(new LegacyLaunchRequest { Url = Url, Method = Method, Content = Content, ContentType = ContentType,
            Headers = Headers, RequireJson = RequireJson, Encoding = Encoding, ThreadCount = ThreadCount, Kind = LegacyLaunchRequestKind.Retry });
    private static Encoding LegacyEncoding(string name) {
#if NETFRAMEWORK
        return Encoding.GetEncoding(name);
#else
        return CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name);
#endif
    }
    private static Encoding LegacyEncoding(int codePage) {
#if NETFRAMEWORK
        return Encoding.GetEncoding(codePage);
#else
        return CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Encoding.GetEncoding(codePage);
#endif
    }
    private volatile MinecraftLaunchLog? launchLog;
    public MinecraftLaunchLog? CurrentLaunchLog => launchLog;

    public void McLaunchLog(string text, LogLevel level = LogLevel.Info) => WriteLaunchLog(text, level, true);
    private void WriteLaunchLog(string text, LogLevel level, bool display) {
        text = host.FilterUserName(host.FilterAccessToken(text, '*'), '*');
        if (display) launchLog?.Write($"[{DateTime.Now:HH:mm:ss}] {text}");
        if (host.Debug()) host.DebugLog?.Invoke($"[{DateTime.Now:HH':'mm':'ss'.'fff}] {text}\r\n");
        Logger.Log(text, level);
    }
    private void Hint(string text, LegacyLaunchHint kind = LegacyLaunchHint.Default) => host.Hint(text, kind);
}
