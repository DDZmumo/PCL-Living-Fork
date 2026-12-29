// SPDX-License-Identifier: MPL-2.0
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private const string PersonalProfile = "personal-options.json";
    private sealed record PersonalInstance(string VersionPath,string GameFolder,bool SyncEnabled,bool VersionValid,
        int VanillaMajor):IPersonalOptionsInstance;

    private static string? ValidPersonal(string key,string? text) {
        if (text == null || text.Any(char.IsControl)) return null;
        try {
            string result = PersonalOptionsCatalog.ValidateValue(key,text);
            if (key.StartsWith("key_",StringComparison.Ordinal) &&
                !LaunchMatch(result,@"\Akey\.(?:keyboard|mouse)\.[a-z0-9._-]{1,64}(?::[A-Z0-9_+.-]{1,32}){0,4}\z")) return null;
            return result;
        } catch (IOException) {return null;}
    }

    private static void SetInitialLanguage(string game,McVersion version,bool chinese) {
        string relative = "options.txt";
        if (!File.Exists(Under(game,relative)) && File.Exists(Under(game,"config/yosbr/options.txt")))
            relative = "config/yosbr/options.txt";
        string path = Under(game,relative);
        PackageBoundary(game,path);
        if (PersonalOptionsFiles.Read(path) is byte[] bytes) {
            var settings = PersonalOptionsRules.Parse(PersonalOptionsRules.Decode(bytes));
            // A world need not have been created: an explicit player or pack
            // language always wins, including on a server-only installation.
            if (settings.TryGetValue("lang",out string? language) && !string.IsNullOrWhiteSpace(language) &&
                !language.Trim().Equals("none",StringComparison.OrdinalIgnoreCase)) return;
        }
        PackageBoundary(game,Under(game,relative+".pcl-backup"));
        PersonalOptionsFiles.ApplyDefaultLanguage(game,chinese,version,_=>{},()=>null);
    }

    // The profile belongs to this macOS account, independently of the current
    // game root. Only the shared catalog's vanilla fields cross the IPC boundary.
    static object PersonalOptions(JObject input,CancellationToken token) {
        token.ThrowIfCancellationRequested();
        string action = input.Value<string>("action") ?? "preview";
        string support = Root(new JObject {["root"]=input.Value<string>("profileRoot")});
        string folder = Under(support,"PersonalSettings");
        bool writing = action != "preview";
        var supportBinding = DirectoryBinding.Capture(support);
        if (writing) Directory.CreateDirectory(folder);
        using var profileLock = writing ? new FileStream(Under(folder,".options.lock"),FileMode.OpenOrCreate,
            FileAccess.ReadWrite,FileShare.None) : null;
        var data = new LocalGameDataStore(()=>folder,(baseFolder,path)=>{
            supportBinding.Verify();
            Boundary(baseFolder,path);
            // The Mac host tracks its own process and returns a scoped baseline
            // on exit. Never accept an arbitrary journal pointing at another folder.
            if (Path.GetFileName(path) == "options-sessions" && Directory.Exists(path))
                throw new IOException("个人设置目录中发现未知会话记录。");
        });
        Under(folder,PersonalProfile+".pcl-backup");
        var approved = PersonalOptionsCatalog.Items.Select(p=>p.Key).ToHashSet(StringComparer.Ordinal);
        if (input["keys"] != null) {
            if (input["keys"] is not JArray {Count:<=128} selection ||
                selection.Any(k=>k.Type != JTokenType.String || !approved.Contains(k.ToString())))
                throw new IOException("同步项目无效。");
            approved.IntersectWith(selection.Values<string>().OfType<string>());
        }
        string? id = input.Value<string>("id");
        string root = id == null ? "" : Root(input);
        PersonalInstance? instance = null;
        McVersion? selectedVersion = null;
        DirectoryBinding? versionBinding = null,gameBinding = null;
        using var instanceLease = new InstanceLease();
        string? guardPath = null;
        if (id != null) {
            string version = VersionDirectory(input),game = InstanceDirectory(input);
            if (folder == game || folder.StartsWith(game+"/",StringComparison.Ordinal))
                throw new IOException("个人设置目录不能放在游戏文件夹内。");
            if (writing) {
                instanceLease.Acquire(root,Name(id),false);
                if (game == root) instanceLease.Acquire(root,".shared",false);
                guardPath = Under(root,".workbench",game == root ? ".shared":id,"keybindings.lock");
                Directory.CreateDirectory(Path.GetDirectoryName(guardPath)!);
            }
            versionBinding = DirectoryBinding.Capture(version);
            gameBinding = DirectoryBinding.Capture(game);
            Under(game,"options.txt");
            if (writing) Under(game,"options.txt.pcl-backup");
            if (action == "prepare" && !File.Exists(Under(game,"options.txt"))) Under(game,"config/yosbr/options.txt");
            if (action == "capture") Under(game,"logs/latest.log");
            var profile = selectedVersion = ReadProfile(root,id).Game;
            instance = new(version,game,input.Value<bool>("enabled"),profile.Valid,profile.Vanilla.Major);
        }
        using var keyLock = guardPath == null ? null : new FileStream(guardPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        bool Active() => instance != null && Backups(root,instance.GameFolder).HasActiveGame(instance.GameFolder);
        if (writing && Active()) throw new IOException("请先退出游戏，再同步个人设置。");
        if (action=="prepare" && input["firstChinese"]?.Type == JTokenType.Boolean &&
            instance != null && selectedVersion != null) {
            token.ThrowIfCancellationRequested();
            versionBinding!.Verify();
            gameBinding!.Verify();
            SetInitialLanguage(instance.GameFolder,selectedVersion,input.Value<bool>("firstChinese"));
            if (!instance.SyncEnabled) return new {session=(object?)null};
        }
        object gate = new();
        var options = new PersonalOptionsManagement(data,gate,approved.Contains,Active,_=>{});
        var flow = new PersonalOptionsFlow(data,gate,Active,
            path=>instance?.VersionPath == path ? instance : throw new IOException("本次同步的版本已变化。"),
            approved.Contains,_=>{},(a,b)=>a == b,(_,_)=>{},()=>new PersonalOptionsSessionData(),
            captureEnabled:()=>input.Value<bool>("writeBack"),existingOnly:true);
        string context = LocalGameDataStore.Hash(Encoding.UTF8.GetBytes($"{versionBinding}\n{gameBinding}"));

        (JObject Profile,PersonalOptionsPreview Plan,string Stamp) Snapshot() {
            var profile = options.Profile();
            if (profile["values"] is not (null or JObject) || profile["conflicts"] is not (null or JObject))
                throw new IOException("本机个人方案格式异常。");
            if (profile["values"] is JObject values) foreach (var value in values.Properties()) {
                if (!PersonalOptionsCatalog.Contains(value.Name) || value.Value.Type != JTokenType.String ||
                    ValidPersonal(value.Name,value.Value.ToString()) == null) throw new IOException("本机个人方案中有无效设置。");
            }
            var preview = instance != null ? options.Preview(instance) : new PersonalOptionsPreview {
                Saved = profile["values"] as JObject ?? new JObject(),HasProfile = profile["values"] is JObject {Count:>0}
            };
            string stamp = LocalGameDataStore.Hash(Encoding.UTF8.GetBytes(
                $"{context}\n{preview.FileHash}\n{profile.ToString(Formatting.None)}"));
            return (profile,preview,stamp);
        }
        var (global,preview,stamp) = Snapshot();
        PersonalInstance Target() => instance ?? throw new IOException("请选择一个已安装的版本。");
        if (action is not ("preview" or "prepare" or "capture") && (input.Value<string>("stamp") != stamp ||
            input["confirmed"]?.Type != JTokenType.Boolean || !input.Value<bool>("confirmed")))
            throw new IOException("方案或游戏文件已变化，请重新预览并确认。");
        token.ThrowIfCancellationRequested();
        supportBinding.Verify();
        versionBinding?.Verify();
        gameBinding?.Verify();
        if (writing && instance != null && BindingStamp(instance.GameFolder) != (preview.HasFile ? preview.FileHash : null))
            throw new IOException("游戏设置在预览期间发生变化。");
        string message = "";
        switch (action) {
            case "preview":break;
            case "import": {
                approved.RemoveWhere(k=>ValidPersonal(k,(string?)preview.Current[k]) == null);
                if (approved.Count == 0) throw new IOException("当前版本没有选中的有效设置，请先正常运行一次游戏。");
                flow.ImportFrom(Target(),approved.Contains,id);
                message = $"已从此版本导入 {approved.Count} 项设置";
                break;
            }
            case "apply":case "writeBack": {
                if (!Target().VersionValid) throw new IOException("无法识别此版本的个人设置格式。");
                bool back = action == "writeBack";
                if (back && preview.Changed.Any(key=>ValidPersonal(key,(string?)preview.Current[key]) == null))
                    throw new IOException("游戏中的一项设置无效，请取消勾选后再试。");
                int count = options.Transfer(Target(),preview,back);
                message = back ? $"已回写 {count} 项设置到全局方案":$"已从全局方案应用 {count} 项设置";
                break;
            }
            case "edit":case "editLocal": {
                bool local = action == "editLocal";
                if (input["changes"] is not JObject {Count:>0 and <=128} changes)
                    throw new IOException("请先选择要保存的设置。");
                var edits = new List<PersonalOptionEdit>();
                foreach (var p in changes.Properties()) {
                    if (p.Value.Type != JTokenType.String || !PersonalOptionsCatalog.Contains(p.Name) ||
                        ValidPersonal(p.Name,p.Value.ToString()) is not string value)
                        throw new IOException("请检查按键名称或滑块范围。");
                    if (global["conflicts"]?[p.Name] != null) throw new IOException("请先处理这项设置的同步冲突。");
                    edits.Add(new(p.Name,value,(string?)(local ? preview.Current:preview.Saved)[p.Name]));
                }
                if (local) options.EditInstanceValues(Target(),edits); else options.EditValues(edits);
                message = local ? "已保存此版本的个人设置":"已保存全局个人方案";
                break;
            }
            case "resolve": {
                string key = input.Value<string>("key") ?? "";
                if (!PersonalOptionsCatalog.Contains(key) || global["conflicts"]?[key] is not JObject record ||
                    input["useGame"]?.Type != JTokenType.Boolean || ValidPersonal(key,(string?)record["game"]) == null)
                    throw new IOException("冲突已变化，请重新读取。");
                options.Resolve(key,input.Value<bool>("useGame"),record);
                message = "已处理同步冲突";
                break;
            }
            case "prepare": {
                var target = Target();
                if (!target.VersionValid || !target.SyncEnabled || !preview.HasProfile || approved.Count == 0)
                    return new {session=(object?)null};
                var state = flow.Prepare(target);
                if (state == null || !input.Value<bool>("writeBack") || state.Baseline == null || state.Baseline.Count == 0)
                    return new {session=(object?)null};
                return new {session=new {context,baseline=state.Baseline,started=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}};
            }
            case "capture": {
                var target = Target();
                if (!target.SyncEnabled || !target.VersionValid || !input.Value<bool>("writeBack") ||
                    input["session"] is not JObject session || session.Value<string>("context") != context ||
                    session["baseline"] is not JObject {Count:>0 and <=128} baseline ||
                    session.Value<long>("started") is not (> 0 and < 253402300799999))
                    throw new IOException("本次游戏目录或回写会话已变化，未修改全局设置。");
                var keys = baseline.Properties().Select(p=>p.Name).Where(k=>approved.Contains(k) &&
                    ValidPersonal(k,(string?)baseline[k]) != null && ValidPersonal(k,(string?)preview.Current[k]) != null)
                    .ToHashSet(StringComparer.Ordinal);
                var state = new PersonalOptionsSessionData { VersionPath=target.VersionPath, GameFolder=target.GameFolder,
                    Baseline=baseline, Keys=keys };
                flow.Capture(state,DateTimeOffset.FromUnixTimeMilliseconds(session.Value<long>("started")).UtcDateTime);
                int count = (options.Profile()["conflicts"] as JObject)?.Count ?? 0;
                return new { id = count > 0 ? $"个人设置有 {count} 处冲突，请在游戏设置同步中处理":"已检查个人设置回写",conflicts=count };
            }
            default:throw new IOException("未知的个人设置操作。");
        }
        if (writing) (global,preview,stamp) = Snapshot();
        return PersonalOptionsView(global,preview,stamp,message);
    }

    private static object PersonalOptionsView(JObject profile,PersonalOptionsPreview preview,string stamp,string message) {
        var rows = PersonalOptionsCatalog.Items.Select(p=>{
            string? local = ValidPersonal(p.Key,(string?)preview.Current[p.Key]);
            string? saved = ValidPersonal(p.Key,(string?)preview.Saved[p.Key]);
            bool binding = p.Key.StartsWith("key_",StringComparison.Ordinal);
            var pending = profile["conflicts"]?[p.Key] as JObject;
            string? Format(string? value) => value == null ? null : binding ? InstanceKeybindingView.DisplayKey(value) :
                PersonalOptionsCatalog.IsToggle(p.Key) ? value == "true" ? "开启":"关闭" :
                PersonalOptionsCatalog.SliderText(p.Key,PersonalOptionsCatalog.SliderValue(p.Key,value));
            return new {
                id=p.Key,title=p.Title,category=p.Category,kind=binding ? "key":PersonalOptionsCatalog.IsToggle(p.Key) ? "toggle":"slider",
                maximum=PersonalOptionsCatalog.SliderMaximum(p.Key),hasLocal=preview.Current[p.Key] != null,
                changed=preview.Changed.Contains(p.Key),local,saved,localLabel=Format(local),savedLabel=Format(saved),
                conflict=pending==null ? null : new {
                    baseline=Format(ValidPersonal(p.Key,(string?)pending["baseline"])),
                    game=Format(ValidPersonal(p.Key,(string?)pending["game"])),
                    profile=Format(ValidPersonal(p.Key,(string?)pending["profile"]))
                }
            };
        }).ToArray();
        return new {stamp,rows,message,hasFile=preview.HasFile,
            source=profile["importSource"]?.Value<string>("name"),
            updated=profile.Value<DateTime?>("updatedUtc")?.ToLocalTime().ToString("yyyy-MM-dd HH:mm")};
    }
}
