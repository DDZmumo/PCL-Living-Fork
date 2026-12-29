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
    public (string OAuthAccessToken, string OAuthRefreshToken) MsLoginStep1Refresh(string Code, CancellationToken cancellation = default) =>
        MicrosoftLoginNetwork.Execute(MicrosoftLoginStage.Refresh, token => {
            McLaunchLog("开始微软登录步骤 1/6（刷新登录）");

            string response;
            try {
                response = MicrosoftRequest(MicrosoftLoginStage.Refresh, token,
                    $"client_id={host.OAuthClientId()}&refresh_token={StringUtils.FormUrlEscape(Code)}" +
                    "&grant_type=refresh_token&scope=XboxLive.signin%20offline_access",
                    contentType: "application/x-www-form-urlencoded",
                    headers: new[,] { { "Accept-Language", "en-US,en;q=0.5" }, { "X-Requested-With", "XMLHttpRequest" } });
            } catch (HttpRequestCodeException ex) when (ex.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) {
                string body = ex.Response ?? "";
                if (body.Contains("Account security interrupt") || body.Contains("service abuse")) {
                    MyMsgBox(LauncherText.Get("此账号的登录受到限制，请前往 Microsoft 账号页面检查安全状态。"),
                        LauncherText.Get("登录失败"), LauncherText.Get("我知道了"), IsWarn: true);
                    throw new OperationCanceledException();
                }
                if (body.ContainsIgnoreCase("invalid_grant") || body.ContainsIgnoreCase("interaction_required") ||
                    body.ContainsIgnoreCase("must sign in again") || body.ContainsIgnoreCase("expired") ||
                    body.Contains("refresh_token") && body.ContainsIgnoreCase("is not valid"))
                    return ("Relogin", "");
                throw;
            }
            var result = JObject.Parse(response);
            return (RequiredField(result, "access_token"), RequiredField(result, "refresh_token"));
        }, cancellation);

    public string MsLoginStep2(string AccessToken, CancellationToken cancellation = default) =>
        MicrosoftLoginNetwork.Execute(MicrosoftLoginStage.Xbox, token => {
            McLaunchLog("开始微软登录步骤 2/6");
            var payload = new JObject {
                ["Properties"] = new JObject {
                    ["AuthMethod"] = "RPS", ["SiteName"] = "user.auth.xboxlive.com",
                    ["RpsTicket"] = AccessToken.StartsWithF("d=") ? AccessToken : "d=" + AccessToken
                },
                ["RelyingParty"] = "http://auth.xboxlive.com", ["TokenType"] = "JWT"
            };
            string response = MicrosoftRequest(MicrosoftLoginStage.Xbox, token, payload.ToString(Newtonsoft.Json.Formatting.None));
            return RequiredField(JObject.Parse(response), "Token");
        }, cancellation);

    public (string XSTSToken, string UHS) MsLoginStep3(string XBLToken, CancellationToken cancellation = default) =>
        MicrosoftLoginNetwork.Execute(MicrosoftLoginStage.Xsts, token => {
            McLaunchLog("开始微软登录步骤 3/6");
            var payload = new JObject {
                ["Properties"] = new JObject { ["SandboxId"] = "RETAIL", ["UserTokens"] = new JArray(XBLToken) },
                ["RelyingParty"] = "rp://api.minecraftservices.com/", ["TokenType"] = "JWT"
            };
            string response;
            try {
                response = MicrosoftRequest(MicrosoftLoginStage.Xsts, token, payload.ToString(Newtonsoft.Json.Formatting.None));
            } catch (HttpRequestCodeException ex) when (ex.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) {
                if (ex.Response?.Contains("2148916233") == true) {
                    if (MyMsgBox(LauncherText.Get("你尚未注册 Xbox 账户，请在注册后再登录。"), LauncherText.Get("登录提示"),
                        LauncherText.Get("注册"), LauncherText.Get("取消")) == 1) host.OpenWebsite("https://signup.live.com/signup");
                } else {
                    string message = ex.Response switch {
                        { } body when body.Contains("2148916227") => "Xbox 拒绝了此次登录，请检查账号状态。",
                        { } body when body.Contains("2148916235") => "当前地区无法使用 Xbox 登录服务，请核对账号地区和服务可用范围。",
                        { } body when body.Contains("2148916238") => "Xbox 登录受年龄或家庭设置限制。请核对账号资料，儿童账号可请家庭组织者确认权限。",
                        _ => null
                    };
                    if (message == null) throw;
                    MyMsgBox(LauncherText.Get(message), LauncherText.Get("登录失败"), LauncherText.Get("我知道了"), IsWarn: true);
                }
                throw new OperationCanceledException();
            }
            var result = JObject.Parse(response);
            return (RequiredField(result, "Token"), RequiredField(result, "DisplayClaims.xui[0].uhs"));
        }, cancellation);

    public (string AccessToken, int ExpiresAt) MsLoginStep4((string XSTSToken, string UHS) Tokens, CancellationToken cancellation = default) =>
        MicrosoftLoginNetwork.Execute(MicrosoftLoginStage.GameToken, token => {
            McLaunchLog("开始微软登录步骤 4/6");

            string Request = new JObject(new JProperty("identityToken", $"XBL3.0 x={Tokens.UHS};{Tokens.XSTSToken}")).ToString(0);
            string Result;
            try
            {
                Result = MicrosoftRequest(MicrosoftLoginStage.GameToken, token, Request);
            }
            catch (HttpRequestCodeException ex) when (ex.StatusCode == HttpStatusCode.Forbidden &&
                ex.Response?.Contains("Invalid app registration", StringComparison.OrdinalIgnoreCase) == true) {
                throw new Exception("$" + LauncherText.Get("此启动器的 Client ID 尚未获 Minecraft 游戏服务认可。请联系启动器维护者。"));
            }
            catch (HttpRequestCodeException ex) when (ex.Response?.Contains("ACCOUNT_SUSPENDED") == true) {
                MyMsgBox(LauncherText.Get("该账号似乎已被微软封禁，无法登录。"), LauncherText.Get("登录失败"), LauncherText.Get("我知道了"), IsWarn: true);
                throw new OperationCanceledException();
            }
            var result = JObject.Parse(Result);
            if (result["expires_in"] is not JValue ttl || !long.TryParse(ttl.ToString(), out long lifetime) || lifetime is <= 0 or > int.MaxValue)
                throw new InvalidDataException("Invalid token lifetime.");
            return (RequiredField(result, "access_token"), Conversions.ToInteger(checked(lifetime + ToUnixTimestampUtc(DateTime.Now) - 3600L)));
        }, cancellation);

    public void MsLoginStep5(string AccessToken, CancellationToken cancellation = default) =>
        MicrosoftLoginNetwork.Execute(MicrosoftLoginStage.Entitlements, token => {
            McLaunchLog("开始微软登录步骤 5/6");
            string Result = MicrosoftRequest(MicrosoftLoginStage.Entitlements, token, headers: Bearer(AccessToken));
            if (JObject.Parse(Result)["items"] is not JArray items) throw new InvalidDataException("Missing entitlements.");
            if (items.Count == 0) {
                if (MyMsgBox(LauncherText.Get("你尚未购买正版 Minecraft，或者 Xbox Game Pass 已到期。"), LauncherText.Get("登录失败"), LauncherText.Get("购买 Minecraft"), LauncherText.Get("取消")) == 1)
                    host.OpenWebsite("https://www.xbox.com/zh-cn/games/store/minecraft-java-bedrock-edition-for-pc/9nxp44l49shj");
                throw new OperationCanceledException();
            }
            return true;
        }, cancellation);

    public (string UUID, string UserName, string ProfileJson) MsLoginStep6(string AccessToken, CancellationToken cancellation = default) =>
        MicrosoftLoginNetwork.Execute(MicrosoftLoginStage.Profile, token => {
            McLaunchLog("开始微软登录步骤 6/6");

            string Result;
            try
            {
                Result = MicrosoftRequest(MicrosoftLoginStage.Profile, token, headers: Bearer(AccessToken));
            }
            catch (HttpRequestCodeException ex) when (ex.StatusCode == HttpStatusCode.NotFound) {
                host.NewThread(() => {
                    if (MyMsgBox(LauncherText.Get("请先创建 Minecraft 玩家档案，然后再重新登录。"), LauncherText.Get("登录失败"),
                        LauncherText.Get("创建档案"), LauncherText.Get("取消")) == 1)
                        host.OpenWebsite("https://www.minecraft.net/zh-hans/msaprofile/mygames/editprofile");
                }, "Login Failed: Create Profile");
                throw new OperationCanceledException();
            }
            var profile = JObject.Parse(Result);
            return (RequiredField(profile, "id"), RequiredField(profile, "name"), Result);
        }, cancellation);

    private static string[,] Bearer(string accessToken) => new[,] { { "Authorization", "Bearer " + accessToken } };
    private static string RequiredField(JObject data, string path) =>
        data.SelectToken(path) is JValue { Type: JTokenType.String, Value: string value } && !string.IsNullOrWhiteSpace(value)
            ? value : throw new InvalidDataException("Missing login response field: " + path);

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

    public (string OAuthAccessToken, string OAuthRefreshToken) MsLoginStep1New(LegacyLaunchTask<TMicrosoft, ILegacyLaunchLoginResult> data) {
        while (true) {
            McLaunchLog("开始微软登录步骤 1/6（原始登录）");
            JObject prepared = MicrosoftLoginNetwork.Execute(MicrosoftLoginStage.DeviceCode, token =>
                JObject.Parse(MicrosoftRequest(MicrosoftLoginStage.DeviceCode, token,
                    $"client_id={host.OAuthClientId()}&tenant=/consumers&scope=XboxLive.signin%20offline_access",
                    contentType: "application/x-www-form-urlencoded")), data.CreateCancellationToken?.Invoke() ?? default);
            if (data.IsCanceled) throw new OperationCanceledException();
            MicrosoftLoginNetwork.ValidateDeviceChallenge(prepared);
            McLaunchLog("已获取 Microsoft 登录代码，等待用户授权。");
            var prompt = host.DeviceLoginPrompt(prepared);
            LegacyLaunchDeviceResult result;
            try {
                while ((result = prompt.Poll()) == null) {
                    if (data.IsCanceled) throw new OperationCanceledException();
                    Thread.Sleep(100);
                }
            } catch {
                prompt.Cancel?.Invoke();
                throw;
            }
            if (data.IsCanceled) throw new OperationCanceledException();
            if (result.Kind == LegacyLaunchDeviceResultKind.Restart) {
                if (MyMsgBox("请在登录时选择 “其他登录方法”，然后选择 “使用我的密码”。\r\n如果没有该选项，请选择 “设置密码”，设置完毕后再登录。",
                    "需要使用密码登录", "重新登录", "设置密码", LauncherText.Get("取消"), Button2Action: () => host.OpenWebsite("https://account.live.com/password/Change")) == 1) continue;
                throw new OperationCanceledException();
            }
            if (result.Kind == LegacyLaunchDeviceResultKind.Error) throw result.Error;
            return (result.AccessToken, result.RefreshToken);
        }
    }

}
