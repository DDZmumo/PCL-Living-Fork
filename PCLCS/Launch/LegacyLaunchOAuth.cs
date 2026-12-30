#nullable disable
using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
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
    public object McLoginMojangUuid(string Name, bool ThrowOnNotFound)
    {
        if (Name.Trim().Length == 0)
            return new string('0', 32);
        // 从缓存获取
        string Uuid = host.ReadIni(host.TempFolder() + @"Cache\Uuid\Mojang.ini", Name, "");
        if (Strings.Len(Uuid) == 32)
            return Uuid;
        // 从官网获取
        try
        {
            JObject GotJson = (JObject)SendRequest("https://api.mojang.com/users/profiles/minecraft/" + Name, RequireJson: true).DeserializeJson();
            if (GotJson is null)
                throw new FileNotFoundException("正版玩家档案不存在（" + Name + "）");
            Uuid = (string)(GotJson["id"] ?? "");
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, $"从官网获取正版 Uuid 失败（{Name}）");
            if (!ThrowOnNotFound && ex.GetType().Name == "FileNotFoundException")
            {
                Uuid = OfflinePlayerUuid.GetDefault(Name); // 玩家档案不存在，不能把同名离线角色的自定义 UUID 写入正版缓存
            }
            else
            {
                throw new Exception("从官网获取正版 Uuid 失败", ex);
            }
        }
        // 写入缓存
        if (!(Strings.Len(Uuid) == 32))
            throw new Exception("获取的正版 Uuid 长度不足（" + Uuid + "）");
        host.WriteIni(host.TempFolder() + @"Cache\Uuid\Mojang.ini", Name, Uuid);
        return Uuid;
    }


    public object McLoginLegacyUuid(string Name) => OfflinePlayerUuid.Get(Name);

    private MicrosoftAccountProtocol Microsoft => new(host.OAuthClientId(), host.Request, host.PresentDeviceChallenge,
        host.ResolveAccountIssue, text => McLaunchLog(text));

    public (string OAuthAccessToken, string OAuthRefreshToken) MsLoginStep1New(LegacyLaunchTask<TMicrosoft, ILegacyLaunchLoginResult> data) =>
        Microsoft.DeviceGrant(data.CreateCancellationToken?.Invoke() ?? default);
    public (string OAuthAccessToken, string OAuthRefreshToken) MsLoginStep1Refresh(string code, CancellationToken cancellation = default) =>
        Microsoft.MsLoginStep1Refresh(code, cancellation);
    public string MsLoginStep2(string accessToken, CancellationToken cancellation = default) => Microsoft.MsLoginStep2(accessToken, cancellation);
    public (string XSTSToken, string UHS) MsLoginStep3(string token, CancellationToken cancellation = default) => Microsoft.MsLoginStep3(token, cancellation);
    public (string AccessToken, int ExpiresAt) MsLoginStep4((string XSTSToken, string UHS) tokens, CancellationToken cancellation = default) =>
        Microsoft.MsLoginStep4(tokens, cancellation);
    public void MsLoginStep5(string token, CancellationToken cancellation = default) => Microsoft.MsLoginStep5(token, cancellation);
    public (string UUID, string UserName, string ProfileJson) MsLoginStep6(string token, CancellationToken cancellation = default) =>
        Microsoft.MsLoginStep6(token, cancellation);
}
