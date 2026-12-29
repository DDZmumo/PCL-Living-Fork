// SPDX-License-Identifier: MPL-2.0
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

// One operation per child. Standard output is a stream of JSON records.
// Only a final success record authorizes the UI to publish a changed selection.
internal static partial class Host {
    static readonly HttpClient Net = new(new HttpClientHandler {
        AllowAutoRedirect = false, UseCookies = false, MaxConnectionsPerServer = 10
    }) { Timeout = TimeSpan.FromMinutes(3) };

    static void Emit(object record) => Console.WriteLine(JsonConvert.SerializeObject(record, Formatting.None));
    static void Report(string title, double fraction) =>
        Emit(new { progress = Math.Clamp(progressOffset + fraction * (1 - progressOffset), 0, 1), title });

    static async Task<int> Main(string[] args) {
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        var version = typeof(Host).Assembly.GetName().Version?.ToString(3);
        Net.DefaultRequestHeaders.UserAgent.ParseAdd($"PCL-Living-Fork/{version} (macOS; github.com/DDZmumo/PCL-Living-Fork)");
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_,e) => { e.Cancel = true; stop.Cancel(); };
        var token = stop.Token;
        try {
            string text = await Console.In.ReadToEndAsync(token);
            if (text.Length > 1_048_576) throw new InvalidDataException("请求内容过长。");
            JObject input = JObject.Parse(text);
            BindDirectory(input);
            string command = args.Single();
            object result;
            await using (TransferMetrics.Observe(command, Emit)) {
                result = command switch {
                    "status" => new { protocol = 1, core = typeof(McVersion).Assembly.GetName().Name },
                    "account" => await Account(input,token),
                    "resourceIndex" => await ResourceIndex(input,token),
                    "saveResource" => await SaveResource(input,token),
                    "runReport" => await RunReport(input,token),
                    "saveVersion" => await SaveVersion(input,token),
                    "scan" => Scan(input),
                    "instanceStats" => InstanceStats(input,token),
                    "worldResource" => await WorldResource(input,token),
                    "luck" => DailyLuck(input),
                    "identity" => PlayerIdentity(input),
                    "skins" => Skins(input,token),
                    "catalog" => await Catalog(input, token),
                    "loaders" => await LoaderVersions(input, token),
                    "modpack" => await Modpack(input, token),
                    "packSearch" => await PackSearch(input, token),
                    "packFile" => await PackFile(input, token),
                    "syncOptions" => SyncOptions(input, token),
                    "updates" => await Updates(input,token),
                    "updateLocal" => await UpdateLocal(input,token),
                    "setResourceLock" => SetResourceLock(input),
                    "setEnabled" => SetEnabled(input,token),
                    "localResources" => LocalResources(input, token),
                    "localImport" => await LocalImport(input, token),
                    "localFolder" => LocalFolder(input),
                    "resourceExport" => await ExportResources(input,token),
                    "schematicPreview" => SchematicPreview(input, token),
                    "bindings" => Bindings(input, token),
                    "bindKey" => BindKey(input, token),
                    "recentWorld" => RecentWorld(input, token),
                    "clone" => await CloneInstance(input, token),
                    "projectVersions" => await ProjectVersions(input, token),
                    "install" => await Install(input, token),
                    "runtime" => await InstallRuntime(input, token),
                    "repair" => await Repair(input, token),
                    "launch" => Launch(input,token),
                    "inspect" => InspectInstance(input, token),
                    "completeDependencies" => await CompleteDependencies(input,token),
                    "cursePack" => await CursePack(input,token),
                    "dependencies" => Dependencies(input,token),
                    "backup" => await Backup(input, token),
                    "restore" => await Restore(input, token),
                    "toggle" => ToggleMod(input),
                    "memory" => RecommendMemory(input),
                    "server" => ValidateServer(input),
                    "search" => await SearchProjects(input, token),
                    "resource" => await InstallResource(input, token),
                    _ => throw new ArgumentException("不支持的工作台操作。")
                };
            }
            Emit(new { result });
            return 0;
        } catch (OperationCanceledException) {
            Emit(new { error = stop.IsCancellationRequested ? "已取消操作。" : "连接超时，请稍后重试。" });
        } catch (Exception error) {
            var message = error switch {
                HttpRequestException http => $"网络请求失败（{http.StatusCode?.ToString() ?? "无法连接"}），请检查连接后重试。",
                JsonException => "无法读取版本或资源清单。",
                _ => error.Message
            };
            Emit(new { error = message[..Math.Min(400,message.Length)] });
        }
        return 1;
    }

    static object DailyLuck(JObject input) {
        int score = LegacyDailyLuck.Score(DateTime.Today,input.Value<string>("id") ?? "");
        return new {score,description=LegacyDailyLuck.Description(score)};
    }

    static object RecommendMemory(JObject input) {
        var available = Math.Clamp(input.Value<double>("available"),0,2048);
        int? count = input.Value<int?>("mods");
        double gib = InstanceRamPolicy.Automatic(available, count, false);
        return new { memory = Math.Clamp((int)Math.Round(gib * 1024), 1024, Math.Max(1024, input.Value<int>("max"))) };
    }

    static object ValidateServer(JObject input) {
        string address = input.Value<string>("address")?.Trim() ?? "";
        if (address.Length > 280 || !LegacyServerAddress.TryParse(address, out _, out _))
            throw new IOException("请输入服务器域名或 IP，可附加端口号。");
        return new { address };
    }
}
