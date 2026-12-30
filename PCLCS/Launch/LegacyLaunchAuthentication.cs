#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using MeloongCore;
using MeloongCore.Extensions;
using Microsoft.VisualBasic;
using Microsoft.VisualBasic.CompilerServices;
using Newtonsoft.Json.Linq;

namespace PCLCS;
public sealed partial class LegacyLaunchEngine<TInstance, TState, TCard, TOptions, TData, TServer, TMicrosoft, TOffline, TWatcher>
    where TInstance : LegacyMcInstance<TInstance, TState, TCard>
    where TState : struct, Enum where TCard : struct, Enum where TOptions : class, ILegacyLaunchOptions<TInstance>, new()
    where TData : class, ILegacyLaunchLoginData where TServer : TData, ILegacyLaunchServerData
    where TMicrosoft : TData, ILegacyLaunchMicrosoftData where TOffline : TData, ILegacyLaunchOfflineData where TWatcher : class {
public string McLoginName()
    {
        // 根据当前登录方式优先返回
        switch (Setting<LegacyLaunchLoginType>("LoginType"))
        {
            case LegacyLaunchLoginType.Ms:
                {
                    if (!string.IsNullOrEmpty(Setting<string>("CacheMsV2Name")))
                        return Setting<string>("CacheMsV2Name");
                    break;
                }
            case LegacyLaunchLoginType.Legacy:
                {
                    if (!string.IsNullOrEmpty(Setting<string>("LoginLegacyName")))
                        return Setting<string>("LoginLegacyName").ToString().BeforeFirst("¨");
                    break;
                }
        }
        // 查找所有可能的项
        if (!string.IsNullOrEmpty(Setting<string>("CacheMsV2Name")))
            return Setting<string>("CacheMsV2Name");
        if (!string.IsNullOrEmpty(Setting<string>("LoginLegacyName")))
            return Setting<string>("LoginLegacyName").ToString().BeforeFirst("¨");
        return null;
    }


public string McLoginAble()
    {
        switch (Setting<LegacyLaunchLoginType>("LoginType"))
        {
            case LegacyLaunchLoginType.Ms:
                {
                    if (string.IsNullOrEmpty(Setting<string>("CacheMsV2OAuthRefresh")))
                    {
                        return host.CurrentLoginValidation(5);
                    }
                    else
                    {
                        return "";
                    }
                }
            case LegacyLaunchLoginType.Legacy:
                {
                    return host.CurrentLoginValidation(0);
                }
            case LegacyLaunchLoginType.Auth:
                return host.CurrentLoginValidation(3);
            case LegacyLaunchLoginType.Nide:
                return "请在账号页重新选择登录方式。";

            default:
                {
                    return "未知的登录方式";
                }
        }
    }


public string McLoginAble(TData LoginData)
    {
        switch (((LegacyLaunchLoginType)LoginData.TypeCode))
        {
            case LegacyLaunchLoginType.Ms:
                {
                    return host.LoginValidation(5, LoginData);
                }
            case LegacyLaunchLoginType.Legacy:
                {
                    return host.LoginValidation(0, LoginData);
                }
            case LegacyLaunchLoginType.Nide:
                return "请在账号页重新选择登录方式。";
            case LegacyLaunchLoginType.Auth:
                {
                    return host.LoginValidation(3, LoginData);
                }

            default:
                {
                    return "未知的登录方式";
                }
        }
    }


public TData McLoginInput()
    {
        TData LoginData = null;
        var LoginType = Setting<LegacyLaunchLoginType>("LoginType");
        try
        {
            switch (LoginType)
            {
                case LegacyLaunchLoginType.Legacy:
                    {
                        LoginData = host.LoginInput(0, false);
                        break;
                    }
                case LegacyLaunchLoginType.Ms:
                    {
                        if (string.IsNullOrEmpty(Setting<string>("CacheMsV2OAuthRefresh")))
                        {
                            LoginData = host.LoginInput(5, false);
                        }
                        else
                        {
                            LoginData = host.LoginInput(5, true);
                        }

                        break;
                    }
                case LegacyLaunchLoginType.Auth:
                    LoginData = host.LoginInput(3, false);
                    break;
            }
            return LoginData;
        }
        catch (Exception ex)
        {
            throw new Exception($"获取登录输入信息失败（{LoginType}）", ex);
        }
    }


    private Applications.AccountRequest BeginLogin(ILegacyLaunchLoginData input, string identity, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var requests = host.AccountRequests?.Invoke();
        var account = new Applications.AccountReference((Applications.AccountProvider)input.TypeCode, identity);
        if (input.LoginAttempt is { } reserved)
            return requests?.Owns(reserved, account) == true ? reserved : throw new OperationCanceledException();
        if (requests == null) return null;
        return requests.TryBegin(account, input.AccountGeneration, token) ?? throw new OperationCanceledException();
    }

    public void McLoginMsStart(LegacyLaunchTask<TMicrosoft, ILegacyLaunchLoginResult> data) {
        var input = data.Input;
        if (data.IsCanceled) throw new OperationCanceledException();
        var worker = data.CreateCancellationToken?.Invoke() ?? CancellationToken.None;
        var attempt = BeginLogin(input, string.IsNullOrEmpty(input.Uuid) ? input.UserName : input.Uuid, worker);
        // An explicit sign-in keeps its reservation until the real provider loader
        // has drained. Automatically started providers own their own request.
        using var owned = input.LoginAttempt == null ? attempt : null;
        using var linked = attempt == null ? null : CancellationTokenSource.CreateLinkedTokenSource(worker, attempt.Token);
        var cancellation = linked?.Token ?? worker;
        bool Canceled() => data.IsCanceled || cancellation.IsCancellationRequested;
        try {
            if (Canceled()) throw new OperationCanceledException();
            McLaunchLog("登录方式：正版（" + (string.IsNullOrEmpty(input.UserName) ? "尚未登录" : input.UserName) + "）");
            data.Progress = .05;
            attempt?.ReportProgress(.05);

            var cached = host.AccountSnapshot("CacheMsV2");
            string[] identityFields = ["CacheMsV2Uuid", "CacheMsV2Name", "CacheMsV2OAuthRefresh"];
            var original = identityFields.Select(key => cached.GetValueOrDefault(key)).ToArray();
            MicrosoftAccountGrant grant = null;
            long expires = Conversions.ToLong(cached["CacheMsV2Expires"]);
            LegacyLaunchLoginResult result;
            if (!data.IsForceRestarting && MicrosoftAccountProtocol.CanReuse(input, cached, DateTimeOffset.UtcNow)) {
                var uuid = Conversions.ToString(cached["CacheMsV2Uuid"]);
                result = new() { Name = input.UserName, Type = "Microsoft", AccessToken = Conversions.ToString(cached["CacheMsV2Access"]),
                    Uuid = uuid, ClientToken = uuid, ProfileJson = Conversions.ToString(cached["CacheMsV2ProfileJson"]) };
                McLaunchLog("无需登录，AccessToken 尚未过期");
            } else {
                var protocol = new MicrosoftAccountProtocol(host.OAuthClientId(), host.Request, host.PresentDeviceChallenge,
                    host.ResolveAccountIssue, text => McLaunchLog(text), attempt);
                grant = protocol.Authenticate(input.OAuthRefreshToken, input.UserName, input.RequireOriginalProfileOnReauth,
                    cancellation, value => {
                        if (Canceled()) throw new OperationCanceledException();
                        data.Progress = value;
                    }, input.Uuid);
                expires = grant.ExpiresAt;
                result = new() { AccessToken = grant.AccessToken, Name = grant.Name, Uuid = grant.Uuid,
                    Type = "Microsoft", ClientToken = grant.Uuid, ProfileJson = grant.Profile };
            }
            void Publish() {
                if (Canceled()) throw new OperationCanceledException();
                // A different launcher process can also replace the LF session
                // during a network request. Recheck the store under the commit gate.
                var current = host.AccountSnapshot("CacheMsV2");
                if (!original.SequenceEqual(identityFields.Select(key => current.GetValueOrDefault(key))))
                    throw new OperationCanceledException();
                if (grant != null) {
                    var values = grant.SessionValues();
                    if (input.SelectProviderOnCommit) values["LoginType"] = (int)Applications.AccountProvider.Microsoft;
                    host.SaveMicrosoftSession(values, input.UserName, Canceled);
                }
                data.Output = result;
            }
            // Even cache hits must still belong to the captured request.
            if (attempt == null) Publish(); else attempt.Commit(Publish);
            McLaunchLog($"微软登录结束，AccessToken 将在 {DateTimeOffset.FromUnixTimeSeconds(expires).LocalDateTime} 过期");
            host.WriteSetting("HintBuy", true);
        } catch (Exception error) {
            if (!Canceled()) attempt?.Fail(error);
            throw;
        }
    }

    public void McLoginLegacyStart(LegacyLaunchTask<TOffline, ILegacyLaunchLoginResult> data) {
        var input = data.Input;
        if (data.IsCanceled) throw new OperationCanceledException();
        var worker = data.CreateCancellationToken?.Invoke() ?? CancellationToken.None;
        using var attempt = BeginLogin(input, input.UserName, worker);
        if (data.IsCanceled) throw new OperationCanceledException();
        McLaunchLog("登录方式：离线（" + input.UserName + "）");
        data.Progress = .1;
        attempt?.ReportProgress(.1);
        var account = Applications.OfflineLoginPolicy.Authorize(input.UserName, null, useSavedOverride: true);
        void Publish() {
            if (data.IsCanceled || worker.IsCancellationRequested) throw new OperationCanceledException();
            host.UpdateLegacyNames(names => {
                names.RemoveAll(name => name.Equals(input.UserName, StringComparison.OrdinalIgnoreCase));
                names.Insert(0, input.UserName);
            });
            data.Output = new LegacyLaunchLoginResult { Name = account.Name, Uuid = account.Uuid, Type = "Legacy",
                AccessToken = account.Uuid, ClientToken = account.Uuid };
        }
        if (attempt == null) Publish(); else attempt.Commit(Publish);
    }

    public void McLoginStart(LegacyLaunchTask<TData, ILegacyLaunchLoginResult> data) {
        McLaunchLog("登录加载已开始");
        string check = McLoginAble(data.Input);
        if (!string.IsNullOrEmpty(check)) throw new ArgumentException(check);
        switch ((LegacyLaunchLoginType)data.Input.TypeCode) {
            case LegacyLaunchLoginType.Ms: {
                var loader = host.MicrosoftLoader(); loader.WaitForExit((TMicrosoft)data.Input, McLoginLoader, data.IsForceRestarting); data.Output = loader.Output; break;
            }
            case LegacyLaunchLoginType.Legacy: {
                var loader = host.OfflineLoader(); loader.WaitForExit((TOffline)data.Input, McLoginLoader, data.IsForceRestarting); data.Output = loader.Output; break;
            }
            case LegacyLaunchLoginType.Auth: {
                var loader = host.ServerLoader(data.Input.TypeCode); loader.WaitForExit((TServer)data.Input, McLoginLoader, data.IsForceRestarting); data.Output = loader.Output; break;
            }
            default: throw new NullReferenceException("未获取登录加载器。");
        }
        // The active session presenter already received the provider completion.
        if (host.AccountRequests == null) host.Notify?.Invoke(LaunchNotice.AccountUpdated);
        McLaunchLog("登录加载已结束");
    }

}
