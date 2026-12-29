// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Net;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    // macOS upstream mode publishes its local API port as two network-order
    // bytes under HOME/terracotta. Isolate it from standalone Terracotta and
    // never contact an unrelated helper or an endpoint supplied by a room.
    private sealed class TCSession: IAsyncDisposable {
        private readonly DirectoryBinding work;
        private readonly Process process;
        private HttpClient? http;

        public TCSession(string folder,string executable) {
            if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("陶瓦适配器需要 macOS。");
            string home = Under(folder,".session-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(home,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            work=DirectoryBinding.Capture(home);
            var launch = new ProcessStartInfo(executable) {
                UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,
                RedirectStandardInput=true,WorkingDirectory=home
            };
            launch.Environment.Clear();
            launch.Environment["HOME"]=home;
            launch.Environment["CFFIXED_USER_HOME"]=home;
            launch.Environment["TMPDIR"]=home+"/";
            launch.Environment["PATH"]="/usr/bin:/bin";
            launch.Environment["LANG"]="en_US.UTF-8";
            launch.ArgumentList.Add("--daemon");
            try {
                process=Process.Start(launch) ?? throw new IOException("无法启动陶瓦联机组件。");
                process.StandardInput.Close();
                _=process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
                _=process.StandardError.BaseStream.CopyToAsync(Stream.Null);
            } catch {
                work.Verify();
                Directory.Delete(home,true);
                throw;
            }
        }

        public async Task Connect(string version,CancellationToken token) {
            using var cts=CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(TimeSpan.FromSeconds(14));
            string file=Under(work.Path,"terracotta/terracotta.lock");
            while (!process.HasExited) {
                cts.Token.ThrowIfCancellationRequested();
                work.Verify();
                var info=new FileInfo(file);
                if (info.Exists && info.Length==2) {
                    VerifyNoLinks(file);
                    var bytes=await File.ReadAllBytesAsync(file,cts.Token);
                    if (bytes.Length!=2) throw new IOException("陶瓦本地端口文件无效。");
                    int port=bytes[0]*256+bytes[1];
                    if (port==0) throw new IOException("陶瓦本地端口无效。");
                    http=new HttpClient(new SocketsHttpHandler{AllowAutoRedirect=false,UseProxy=false,UseCookies=false}) {
                        BaseAddress=new Uri($"http://127.0.0.1:{port}/"),
                        Timeout=TimeSpan.FromSeconds(4),MaxResponseContentBufferSize=1024*1024
                    };
                    var meta=JObject.Parse(await http.GetStringAsync("meta",cts.Token));
                    if (meta.Value<string>("version")?.TrimStart('v')!=version ||
                        meta.Value<string>("target_os") is not ("macos" or "darwin"))
                        throw new IOException("陶瓦组件的版本或平台与安装记录不符。");
                    return;
                }
                await Task.Delay(80,cts.Token);
            }
            throw new IOException("陶瓦启动失败，请校验组件或查看系统安全设置。");
        }

        public async Task<object> Request(JObject input,CancellationToken token) {
            if (http==null || process.HasExited) throw new IOException("陶瓦联机组件已停止。");
            return await TCRoom(http,input,token);
        }

        public async ValueTask DisposeAsync() {
            try {
                if (http!=null && !process.HasExited) {
                    try {
                        using var stop=new CancellationTokenSource(TimeSpan.FromMilliseconds(850));
                        using var response=await http.GetAsync("panic?peaceful=true",stop.Token);
                    } catch(Exception e) when(e is OperationCanceledException or IOException or HttpRequestException){}
                }
                if (!process.HasExited && !process.WaitForExit(2400)) {
                    process.Kill(entireProcessTree:true);
                    await process.WaitForExitAsync();
                }
            } finally {
                http?.Dispose();
                process.Dispose();
                work.Verify();
                Directory.Delete(work.Path,true);
            }
        }
    }

    private static async Task<object> TCRoom(HttpClient client,JObject input,CancellationToken token) {
        string? name=input.Value<string>("player")?.Trim();
        if (name?.Length>64 || name?.Any(char.IsControl)==true) throw new IOException("玩家名无效。");
        var action=input.Value<string>("action");
        string room=(input.Value<string>("code")??"").Trim();
        string? command=action switch {
            "host" => "state/scanning",
            "join" when room.Length is >0 and <=512 && !room.Any(char.IsControl) =>
                "state/guesting?room="+Uri.EscapeDataString(room),
            "leave" => "state/ide",
            "state" or "start" => null,
            _ => throw new IOException("请输入有效的联机房间码。")
        };
        if (command!=null) {
            if (!string.IsNullOrEmpty(name) && action is "host" or "join")
                command+=(command.Contains('?')?"&":"?")+"player="+Uri.EscapeDataString(name);
            using var response=await client.GetAsync(command,token);
            if (response.StatusCode==HttpStatusCode.BadRequest) throw new IOException("陶瓦无法接受此房间码，请核对邀请码和当前大厅状态。");
            if (!response.IsSuccessStatusCode) throw new IOException($"陶瓦联机请求失败（HTTP {(int)response.StatusCode}）。");
        }
        var state=JObject.Parse(await client.GetStringAsync("state",token));
        string stage=state.Value<string>("state")??"";
        if (stage is not ("waiting" or "host-scanning" or "host-starting" or "host-ok" or "guest-connecting" or
            "guest-starting" or "guest-ok" or "exception")) throw new IOException("此陶瓦组件使用了未支持的状态。");
        static string? Read(JToken token,string key,int length) =>
            token[key]?.Type==JTokenType.String && token.Value<string>(key) is string text &&
            text.Length<=length && !text.Any(char.IsControl) ? text:null;
        return new {
            state=stage, index=state.Value<long?>("index")??0,
            room=Read(state,"room",512), address=Read(state,"url",280),
            difficulty=Read(state,"difficulty",24),error=state.Value<int?>("type"),
            players=(state["profiles"] as JArray ?? []).OfType<JObject>().Take(512)
                .Select(profile=>new {name=Read(profile,"name",80)??"未知玩家",vendor=Read(profile,"vendor",80),kind=Read(profile,"kind",32)}).ToArray()
        };
    }

    static async Task<int> RunTerracottaSession() {
        static void Respond(object value) {
            Console.WriteLine(JsonConvert.SerializeObject(value,Formatting.None));
            Console.Out.Flush();
        }
        try {
            var line=await Console.In.ReadLineAsync();
            if (line is not {Length:>0 and <=16384}) return 1;
            var request=JObject.Parse(line);
            if (request.Value<string>("action")!="start") return 1;
            BindDirectory(request);
            string folder=TCRoot(request);
            using var lease=TCExclusive(folder);
            var selected=TCSelected(folder);
            var file=TCPath(folder,selected.version);
            var identity=DirectoryBinding.Capture(file);
            if (await TCHealth(folder,selected,CancellationToken.None)!="intact") throw new IOException("陶瓦程序校验失败，请先修复组件。");
            identity.Verify();
            await using var session=new TCSession(folder,file);
            await session.Connect(selected.version,CancellationToken.None);
            while (true) {
                if (request.Value<string>("action")=="stop") break;
                try {Respond(new {result=await session.Request(request,CancellationToken.None)});}
                catch(IOException e) {Respond(new {error=e.Message});}
                catch(Exception e) when(e is JsonException or HttpRequestException or OperationCanceledException) {
                    Respond(new {error="无法读取本地陶瓦状态，请重新连接。"});
                }
                line=await Console.In.ReadLineAsync();
                if (line is not {Length:>0 and <=8192}) break;
                request=JObject.Parse(line);
            }
            return 0;
        } catch(Exception e) {
            Respond(new {error=e is IOException ? e.Message:"启动陶瓦失败，请重新安装或检查组件。"});
            return 1;
        }
    }
}
