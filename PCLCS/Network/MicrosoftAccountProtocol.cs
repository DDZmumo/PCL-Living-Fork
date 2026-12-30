// LF LegacyLaunchOAuth.cs and LegacyLaunchAuthentication.cs, repository LICENCE.
// The desktop adapter handles all choices and external URLs. Only the controlled
// Microsoft transport is allowed to receive the credential-bearing payloads.
using System.Net;

namespace PCLCS;

// Only launcher-authored messages may cross the session boundary. Transport
// exceptions (including messages starting with '$') are never displayed verbatim.
internal sealed class MicrosoftLoginMessage(string message) : Exception(message);

public enum MicrosoftAccountIssue {
    Restricted, RegisterXbox, XboxDenied, XboxRegion, XboxFamily, Suspended, Entitlement, CreateProfile, PasswordRequired
}

internal sealed class MicrosoftAccountGrant {
    internal required string AccessToken;
    internal required string RefreshToken;
    internal required string Profile;
    public required string Name { get; init; }
    public required string Uuid { get; init; }
    public required int ExpiresAt { get; init; }
    internal Dictionary<string, object> SessionValues() => new() {
        ["CacheMsV2OAuthRefresh"] = RefreshToken, ["CacheMsV2Access"] = AccessToken, ["CacheMsV2Uuid"] = Uuid,
        ["CacheMsV2Name"] = Name, ["CacheMsV2ProfileJson"] = Profile, ["CacheMsV2Expires"] = ExpiresAt
    };
}

internal sealed class MicrosoftAccountProtocol(string clientId, Func<LegacyLaunchRequest, string> send,
    Action<MicrosoftDeviceChallenge>? present, Func<MicrosoftAccountIssue, bool>? decide, Action<string>? log,
    Applications.AccountRequest? attempt = null) {
    internal static bool CanReuse(ILegacyLaunchMicrosoftData input, IDictionary<string, object?> cached, DateTimeOffset now) =>
        !string.IsNullOrEmpty(input.UserName) && !string.IsNullOrEmpty(input.OAuthRefreshToken) &&
        cached["CacheMsV2Name"] as string == input.UserName &&
        cached["CacheMsV2OAuthRefresh"] as string == input.OAuthRefreshToken &&
        cached["CacheMsV2Access"] is string { Length: > 0 } &&
        cached["CacheMsV2Uuid"] is string { Length: > 0 } uuid &&
        (string.IsNullOrEmpty(input.Uuid) || string.Equals(uuid, input.Uuid, StringComparison.OrdinalIgnoreCase)) &&
        Convert.ToInt64(cached["CacheMsV2Expires"]) > now.ToUnixTimeSeconds();

    // A transport may include request data in an exception message. Only known
    // network failures are passed to the classifier. Keep local messages typed.
    private string Send(LegacyLaunchRequest request) {
        try { return send(request); }
        catch (OperationCanceledException error) { throw new OperationCanceledException(error.CancellationToken); }
        catch (Exception error) when (error is not (ThreadInterruptedException or MicrosoftLoginFailure) &&
            MicrosoftLoginNetwork.Classify(error, out _) == LoginFailureKind.Unknown) {
            throw new MicrosoftLoginMessage("$未能完成正版登录，请稍后重试。");
        }
    }

    private bool Resolve(MicrosoftAccountIssue issue, CancellationToken cancellation) {
        cancellation.ThrowIfCancellationRequested();
        return attempt?.Decide(issue, cancellation) ?? decide?.Invoke(issue) ?? false;
    }

    public MicrosoftAccountGrant Authenticate(string? refreshToken, string? expectedName, bool requireOriginal,
        CancellationToken cancellation, Action<double>? progress = null, string? expectedUuid = null) {
        void Step(double value) {
            cancellation.ThrowIfCancellationRequested();
            attempt?.ReportProgress(value);
            progress?.Invoke(value);
            cancellation.ThrowIfCancellationRequested();
        }
        bool interactive = string.IsNullOrEmpty(refreshToken);
        var oauth = interactive ? DeviceGrant(cancellation) : MsLoginStep1Refresh(refreshToken!, cancellation);
        if (oauth.OAuthAccessToken == "Relogin") {
            interactive = true;
            oauth = DeviceGrant(cancellation);
        }
        Step(.25);
        var xbox = MsLoginStep2(oauth.OAuthAccessToken, cancellation);
        Step(.4);
        var xsts = MsLoginStep3(xbox, cancellation);
        Step(.55);
        var game = MsLoginStep4(xsts, cancellation);
        Step(.7);
        MsLoginStep5(game.AccessToken, cancellation);
        Step(.85);
        var profile = MsLoginStep6(game.AccessToken, cancellation);
        // The stable profile ID survives a rename, even after interactive
        // reauthorization. Older saved accounts may only have a name.
        if (!string.IsNullOrEmpty(expectedUuid)) {
            if (!Guid.TryParse(expectedUuid, out var expected) || !Guid.TryParse(profile.UUID, out var received) || expected != received)
                throw new OperationCanceledException();
        } else if (interactive && requireOriginal && !string.Equals(expectedName, profile.UserName, StringComparison.OrdinalIgnoreCase))
            throw new OperationCanceledException();
        Step(.98);
        return new() {
            Name = profile.UserName, Uuid = profile.UUID, Profile = profile.ProfileJson, ExpiresAt = game.ExpiresAt,
            AccessToken = game.AccessToken, RefreshToken = oauth.OAuthRefreshToken
        };
    }

    private string MicrosoftRequest(MicrosoftLoginStage stage, CancellationToken token, string? content = null,
        string[,]? headers = null, string contentType = "application/json") =>
        Send(new LegacyLaunchRequest {
            Kind = LegacyLaunchRequestKind.MicrosoftLogin, Url = MicrosoftLoginNetwork.Endpoint(stage).AbsoluteUri,
            Method = content == null ? null : HttpMethod.Post, Content = content, ContentType = contentType,
            Headers = headers, RequireJson = stage != MicrosoftLoginStage.Refresh, Cancellation = token
        });
    public (string OAuthAccessToken, string OAuthRefreshToken) MsLoginStep1Refresh(string Code, CancellationToken cancellation = default) =>
        MicrosoftLoginNetwork.Execute(MicrosoftLoginStage.Refresh, token => {
            log?.Invoke("开始微软登录步骤 1/6（刷新登录）");

            string response;
            try {
                response = MicrosoftRequest(MicrosoftLoginStage.Refresh, token,
                    $"client_id={clientId}&refresh_token={StringUtils.FormUrlEscape(Code)}" +
                    "&grant_type=refresh_token&scope=XboxLive.signin%20offline_access",
                    contentType: "application/x-www-form-urlencoded",
                    headers: new[,] { { "Accept-Language", "en-US,en;q=0.5" }, { "X-Requested-With", "XMLHttpRequest" } });
            } catch (HttpRequestCodeException ex) when (ex.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) {
                string body = ex.Response ?? "";
                if (body.Contains("Account security interrupt") || body.Contains("service abuse")) {
                    Resolve(MicrosoftAccountIssue.Restricted, cancellation);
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
            log?.Invoke("开始微软登录步骤 2/6");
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
            log?.Invoke("开始微软登录步骤 3/6");
            var payload = new JObject {
                ["Properties"] = new JObject { ["SandboxId"] = "RETAIL", ["UserTokens"] = new JArray(XBLToken) },
                ["RelyingParty"] = "rp://api.minecraftservices.com/", ["TokenType"] = "JWT"
            };
            string response;
            try {
                response = MicrosoftRequest(MicrosoftLoginStage.Xsts, token, payload.ToString(Newtonsoft.Json.Formatting.None));
            } catch (HttpRequestCodeException ex) when (ex.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) {
                var issue = ex.Response switch {
                    { } body when body.Contains("2148916233") => MicrosoftAccountIssue.RegisterXbox,
                    { } body when body.Contains("2148916227") => MicrosoftAccountIssue.XboxDenied,
                    { } body when body.Contains("2148916235") => MicrosoftAccountIssue.XboxRegion,
                    { } body when body.Contains("2148916238") => MicrosoftAccountIssue.XboxFamily,
                    _ => (MicrosoftAccountIssue?)null
                };
                if (issue is null) throw;
                Resolve(issue.Value, cancellation);
                throw new OperationCanceledException();
            }
            var result = JObject.Parse(response);
            return (RequiredField(result, "Token"), RequiredField(result, "DisplayClaims.xui[0].uhs"));
        }, cancellation);

    public (string AccessToken, int ExpiresAt) MsLoginStep4((string XSTSToken, string UHS) Tokens, CancellationToken cancellation = default) =>
        MicrosoftLoginNetwork.Execute(MicrosoftLoginStage.GameToken, token => {
            log?.Invoke("开始微软登录步骤 4/6");

            string Request = new JObject(new JProperty("identityToken", $"XBL3.0 x={Tokens.UHS};{Tokens.XSTSToken}")).ToString(0);
            string Result;
            try
            {
                Result = MicrosoftRequest(MicrosoftLoginStage.GameToken, token, Request);
            }
            catch (HttpRequestCodeException ex) when (ex.StatusCode == HttpStatusCode.Forbidden &&
                ex.Response?.Contains("Invalid app registration", StringComparison.OrdinalIgnoreCase) == true) {
                throw new MicrosoftLoginMessage("$" + LauncherText.Get("此启动器的 Client ID 尚未获 Minecraft 游戏服务认可。请联系启动器维护者。"));
            }
            catch (HttpRequestCodeException ex) when (ex.Response?.Contains("ACCOUNT_SUSPENDED") == true) {
                Resolve(MicrosoftAccountIssue.Suspended, cancellation);
                throw new OperationCanceledException();
            }
            var result = JObject.Parse(Result);
            if (result["expires_in"] is not JValue ttl || !long.TryParse(ttl.ToString(), out long lifetime) || lifetime is <= 0 or > int.MaxValue)
                throw new InvalidDataException("Invalid token lifetime.");
            return (RequiredField(result, "access_token"), checked((int)(lifetime + DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 3600L)));
        }, cancellation);

    public void MsLoginStep5(string AccessToken, CancellationToken cancellation = default) =>
        MicrosoftLoginNetwork.Execute(MicrosoftLoginStage.Entitlements, token => {
            log?.Invoke("开始微软登录步骤 5/6");
            string Result = MicrosoftRequest(MicrosoftLoginStage.Entitlements, token, headers: Bearer(AccessToken));
            if (JObject.Parse(Result)["items"] is not JArray items) throw new InvalidDataException("Missing entitlements.");
            if (items.Count == 0) {
                Resolve(MicrosoftAccountIssue.Entitlement, cancellation);
                throw new OperationCanceledException();
            }
            return true;
        }, cancellation);

    public (string UUID, string UserName, string ProfileJson) MsLoginStep6(string AccessToken, CancellationToken cancellation = default) =>
        MicrosoftLoginNetwork.Execute(MicrosoftLoginStage.Profile, token => {
            log?.Invoke("开始微软登录步骤 6/6");

            string Result;
            try
            {
                Result = MicrosoftRequest(MicrosoftLoginStage.Profile, token, headers: Bearer(AccessToken));
            }
            catch (HttpRequestCodeException ex) when (ex.StatusCode == HttpStatusCode.NotFound) {
                Resolve(MicrosoftAccountIssue.CreateProfile, cancellation);
                throw new OperationCanceledException();
            }
            var profile = JObject.Parse(Result);
            return (RequiredField(profile, "id"), RequiredField(profile, "name"), Result);
        }, cancellation);

    private static string[,] Bearer(string accessToken) => new[,] { { "Authorization", "Bearer " + accessToken } };
    private static string RequiredField(JObject data, string path) =>
        data.SelectToken(path) is JValue { Type: JTokenType.String, Value: string value } && !string.IsNullOrWhiteSpace(value)
            ? value : throw new InvalidDataException("Missing login response field: " + path);

    public (string OAuthAccessToken, string OAuthRefreshToken) DeviceGrant(CancellationToken cancellation) {
        if (present == null && attempt == null) throw new InvalidOperationException("Microsoft 设备授权需要显示登录挑战。");
        void Present(MicrosoftDeviceChallenge challenge) {
            if (attempt?.TryPresent(challenge) == true) return;
            if (present == null) throw new InvalidOperationException("Microsoft 设备授权需要显示登录挑战。");
            present(challenge);
        }
        while (true) {
            log?.Invoke("开始微软登录步骤 1/6（原始登录）");
            JObject prepared = MicrosoftLoginNetwork.Execute(MicrosoftLoginStage.DeviceCode, token =>
                JObject.Parse(MicrosoftRequest(MicrosoftLoginStage.DeviceCode, token,
                    $"client_id={clientId}&tenant=/consumers&scope=XboxLive.signin%20offline_access",
                    contentType: "application/x-www-form-urlencoded")), cancellation);
            cancellation.ThrowIfCancellationRequested();
            log?.Invoke("已获取 Microsoft 登录代码，等待用户授权。");
            var result = MicrosoftLoginNetwork.AuthorizeDevice(prepared, clientId, Send, Present, cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (result.Kind == LegacyLaunchDeviceResultKind.Restart) {
                if (Resolve(MicrosoftAccountIssue.PasswordRequired, cancellation)) continue;
                throw new OperationCanceledException();
            }
            return (result.AccessToken, result.RefreshToken);
        }
    }
}
