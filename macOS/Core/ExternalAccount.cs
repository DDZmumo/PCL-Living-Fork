// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    // As in GlassSkinSites, discovery is credential-free. Subsequent requests
    // use the exact accepted API root and never follow redirects. Account IO
    // shares neither cookies nor persistent tokens with Microsoft.
    internal sealed partial class AccountOperations(HttpClient http) {
        private const int MaximumJson = 256 * 1024;
        private const string BadReply = "账号服务返回的数据无效，请稍后重试。";
        private const string LoginAgain = "站点登录已失效，请重新登录并选择角色。";
        private const string Mismatch = "验证服务器未返回所选角色，请重新登录。";
        private const string BadSite = "请填写有效的 HTTPS 验证地址，不能包含账号、查询参数或片段。";
        private sealed class Failure(string message) : Exception(message);
        private sealed record Role(string id, string name);

        internal async Task<object> Run(JObject input, CancellationToken token) {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            try {
                token.ThrowIfCancellationRequested();
                return input.Value<string>("step") switch {
                    "discover" => await Discover(input, deadline.Token),
                    "authenticate" => await Authenticate(input, deadline.Token),
                    "select" => await Select(input, deadline.Token),
                    "invalidate" => await Invalidate(input, deadline.Token),
                    "microsoftProfile" or "uploadSkin" or "chooseCape" => await ManageMicrosoft(input,deadline.Token),
                    "siteProfile" => await SiteAppearance(input,deadline.Token),
                    "previewTexture" or "importTexture" => await ReadTexture(input,deadline.Token),
                    _ => throw new Failure("不支持的账号操作。")
                };
            } catch (Failure) { throw; }
            catch (OperationCanceledException) when (token.IsCancellationRequested) {throw new OperationCanceledException(token);}
            catch (OperationCanceledException) {throw new Failure("连接账号服务超时，请稍后重试。");}
            catch (HttpRequestException) {throw new Failure("无法连接账号服务，请检查网络或验证地址。");}
            // Transport, JSON, filesystem and server error strings may contain
            // an access token, password, logged-in username, or an entire HTML page.
            catch (Exception e) when (e is not OutOfMemoryException) {throw new Failure(BadReply);}
        }

        private static string Field(JToken input, string key, int maximum = 16384) {
            if (input[key] is JValue { Value: string text } && text.Length > 0 && text.Length <= maximum &&
                !text.Any(char.IsControl) && !string.IsNullOrWhiteSpace(text)) return text;
            throw new Failure(BadReply);
        }

        private static string Credential(JToken input, string key) {
            string value = Field(input,key);
            if (value.Any(c => c < 33 || c > 126) || value.StartsWith('-') || value == "0") throw new Failure(BadReply);
            return value;
        }

        private static string UUID(string? value) {
            if (!(Guid.TryParseExact(value,"N",out Guid id) || Guid.TryParseExact(value,"D",out id)) || id == Guid.Empty)
                throw new Failure(Mismatch);
            return id.ToString("N");
        }

        private static Role Character(JToken obj) {
            string name = Field(obj,"name",16);
            if (name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')) throw new Failure("此角色名无法用于游戏，请使用 1 到 16 位字母、数字或下划线。");
            return new(UUID(Field(obj,"id",36)),name);
        }

        private static JObject Parse(byte[] bytes) => JObject.Parse(new UTF8Encoding(false,true).GetString(bytes),
            new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        private static StringContent Json(object value) => new(JsonConvert.SerializeObject(value),Encoding.UTF8,"application/json");
        private static string SafeName(string? input, string fallback) {
            if (string.IsNullOrWhiteSpace(input) || input.Length > 80 ||
                input.Any(c => char.IsControl(c) || c is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069'))
                return fallback;
            return input.Trim();
        }

        internal static Uri SecureSite(string address) {
            if (address.Length is < 1 or > 4096 || address.Any(c => char.IsControl(c) || c is '\\' or '"' or '@' or '?' or '#') ||
                !AuthlibEndpoint.TryParse(address, out Uri uri) || uri.Scheme != Uri.UriSchemeHttps ||
                Uri.UnescapeDataString(uri.AbsolutePath).Any(c => char.IsControl(c) || c == '\\')) throw new Failure(BadSite);
            // Display the ASCII DNS name also sent by the client. Never display
            // a Unicode lookalike as the credential recipient.
            var canonical = new UriBuilder(uri) { Host = uri.IdnHost }.Uri;
            if (canonical.AbsoluteUri.Length > 4096) throw new Failure(BadSite);
            return canonical;
        }

        internal static Uri EnteredSite(string address) {
            address = address.Trim();
            if (AuthlibEndpoint.IsDragLink(address)) {
                if (!AuthlibEndpoint.TryParseDragLink(address,out Uri parsed)) throw new Failure(BadSite);
                address = parsed.AbsoluteUri;
            }
            if (!address.Contains("://",StringComparison.Ordinal)) address = "https://" + address;
            return SecureSite(address);
        }

        private static string RootOf(Uri site) => site.AbsoluteUri.TrimEnd('/');
        private static string Accepted(JObject input) {
            var site = RootOf(SecureSite(Field(input,"server",4096)));
            if (site != input.Value<string>("approvedServer") || site != input.Value<string>("server"))
                throw new Failure("验证地址已更改，请重新确认登录接收方。");
            return site;
        }

        private async Task<HttpResponseMessage> Request(HttpMethod method, Uri address, CancellationToken token,
            HttpContent? content = null, string? bearer = null, bool discovery = false) {
            using var request = new HttpRequestMessage(method, address) { Content = content };
            request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
            if (bearer != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",bearer);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            var response = await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token);
            if (response.RequestMessage?.RequestUri != address || !discovery && (int)response.StatusCode is >= 300 and < 400) {
                response.Dispose();
                throw new Failure("账号服务试图重定向请求，已停止。请确认最终的 HTTPS 地址。");
            }
            return response;
        }

        private static async Task<byte[]> ReadBytes(HttpResponseMessage response, int limit, CancellationToken token) {
            if (response.Content.Headers.ContentLength > limit) throw new Failure("账号服务返回的数据量过大。");
            await response.Content.LoadIntoBufferAsync(limit,token);
            return await response.Content.ReadAsByteArrayAsync(token);
        }

        private static void CheckStatus(HttpResponseMessage response, string? denied = null) {
            if (response.IsSuccessStatusCode) return;
            if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new Failure("请求过于频繁，请稍后重试。");
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new Failure(denied ?? LoginAgain);
            throw new Failure($"账号服务请求失败（HTTP {(int)response.StatusCode}）。");
        }

        private async Task<object> Discover(JObject input, CancellationToken token) {
            var address = EnteredSite(Field(input,"server",8192));
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (visited.Count < 6 && visited.Add(address.AbsoluteUri)) {
                using var response = await Request(HttpMethod.Get,address,token,discovery:true);
                string? location = (int)response.StatusCode is >= 300 and < 400 ? response.Headers.Location?.OriginalString :
                    response.Headers.TryGetValues("X-Authlib-Injector-API-Location",out var values) ? values.Single() : null;
                if (!string.IsNullOrWhiteSpace(location)) {
                    if (!Uri.TryCreate(address,location,out Uri? next)) throw new Failure(BadSite);
                    var target = SecureSite(next.AbsoluteUri);
                    if (target != address) {address = target;continue;}
                }
                CheckStatus(response);
                var json = Parse(await ReadBytes(response,MaximumJson,token));
                if (json["meta"] is not JObject meta) throw new Failure("此地址未提供 Yggdrasil 登录服务。");
                string server = RootOf(address);
                string name = SafeName(meta.Value<string>("serverName"),address.IdnHost);
                string? register = null;
                if (meta["links"]?["register"] is JValue { Value: string link } && Uri.TryCreate(address,link,out Uri? registration) &&
                    registration.Scheme == Uri.UriSchemeHttps && registration.UserInfo.Length == 0 &&
                    registration.GetLeftPart(UriPartial.Authority) == address.GetLeftPart(UriPartial.Authority) &&
                    registration.Query.Length == 0 && registration.Fragment.Length == 0) register = registration.AbsoluteUri;
                return new { server, name, register };
            }
            throw new Failure("验证地址跳转过多，请填写最终的 HTTPS API 地址。");
        }

        private async Task<HttpResponseMessage> Post(string server, string action, object content, CancellationToken token) =>
            await Request(HttpMethod.Post,new Uri(AuthlibEndpoint.ForServer(server)+"/"+action),token,Json(content));

        private static string ReturnedClient(JObject response, string expected) {
            if (Credential(response,"clientToken") != expected) throw new Failure("验证服务器返回的会话与本次请求不匹配。");
            return expected;
        }

        private async Task<object> Authenticate(JObject input, CancellationToken token) {
            string server = Accepted(input);
            string client = Guid.NewGuid().ToString("N");
            using var response = await Post(server,"authenticate",new {
                agent = new {name = "Minecraft", version = 1}, requestUser = true, clientToken = client,
                username = Field(input,"username",320).Trim(), password = Field(input,"password",4096)
            },token);
            CheckStatus(response,"站点拒绝了登录，请检查账号和密码。");
            var json = Parse(await ReadBytes(response,MaximumJson,token));
            string accessToken = Credential(json,"accessToken"), clientToken = ReturnedClient(json,client);
            if (json["availableProfiles"] is not JArray { Count: >0 and <= 256 } roles)
                throw new Failure("此账号没有可用角色。请先在站点创建角色。");
            var profiles = roles.Select(Character).ToArray();
            if (profiles.DistinctBy(p=>p.id).Count() != profiles.Length) throw new Failure(Mismatch);
            var selected = json["selectedProfile"] is JObject selectedRole ? Character(selectedRole) : null;
            if (selected != null && !profiles.Contains(selected)) throw new Failure(Mismatch);
            return new { server, accessToken, clientToken, selectedID = selected?.id, profiles };
        }

        private async Task<object> Select(JObject input, CancellationToken token) {
            string server = Accepted(input);
            var role = Character(input);
            string accessToken = Credential(input,"accessToken"), clientToken = Credential(input,"clientToken");
            string? metadata = null;
            if (input.Value<bool>("launch")) {
                // Do this before refreshing: metadata errors cannot strand a
                // freshly rotated token. No credentials are sent with this GET.
                using var info = await Request(HttpMethod.Get,new Uri(server),token);
                CheckStatus(info);
                var data = Parse(await ReadBytes(info,65536,token));
                if (data["meta"] is not JObject) throw new Failure("验证站点缺少有效的启动信息。");
                metadata = data.ToString(Formatting.None);
            }
            bool selected = false;
            if (role.id == input.Value<string>("selectedID")) {
                using var check = await Post(server,"validate",new {accessToken,clientToken},token);
                selected = check.StatusCode == HttpStatusCode.NoContent;
                if (!selected && check.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)) {
                    CheckStatus(check);
                    throw new Failure(BadReply);
                }
            }
            if (!selected) {
                using var refreshed = await Post(server,"refresh",new {
                    accessToken, clientToken, requestUser = true, selectedProfile = role
                },token);
                CheckStatus(refreshed);
                var json = Parse(await ReadBytes(refreshed,MaximumJson,token));
                if (json["selectedProfile"] is not JObject fresh || Character(fresh) != role) throw new Failure(Mismatch);
                accessToken = Credential(json,"accessToken");
                clientToken = ReturnedClient(json,clientToken);
            }
            return new { server, accessToken, clientToken, selectedID = role.id, metadata };
        }

        private async Task<object> Invalidate(JObject input, CancellationToken token) {
            using var response = await Post(Accepted(input),"invalidate",new {
                accessToken = Credential(input,"accessToken"), clientToken = Credential(input,"clientToken")
            },token);
            if (response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)) CheckStatus(response);
            return new { removed = true };
        }
    }
}
