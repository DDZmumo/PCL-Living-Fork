// SPDX-License-Identifier: MPL-2.0
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed record CrashFinding(string title, string suggestion, string target, string[] details);
    private sealed record CrashAnalysis(CrashFinding[] findings, string? baseline, string[] changes, string? historyWarning) {
        public string ToReport() {
            var result = new StringBuilder("崩溃分析 · 根据本次运行的日志推断，操作前请备份。\n");
            foreach (var item in findings) {
                result.AppendLine().AppendLine(item.title).AppendLine(item.suggestion);
                foreach (var detail in item.details) result.AppendLine("  " + detail);
            }
            if (baseline != null) {
                result.AppendLine().AppendLine("与最近正常运行的还原点对比 · " + baseline);
                result.AppendLine("文件变更只供排查，不能说明它们导致了崩溃。");
                foreach (var change in changes) result.AppendLine("  " + change);
            }
            if (historyWarning != null) result.AppendLine(historyWarning);
            return result.ToString();
        }
    }

    // Deliberately keep the platform-neutral detectors in PCLCS. Map their
    // explanations to actions available on this Mac, including safer alternatives
    // to deleting worlds, replacing drivers and installing old Windows runtimes.
    private static CrashFinding ExplainCrash(string reason, string[] details) {
        var (title, suggestion, target) = reason switch {
            "内存不足" => ("可用内存不足", "关闭占用较大的应用，再检查实例分配的内存。若已分配过多，改为自动分配，或先停用高清资源包与光影。", "setup"),
            "使用32位Java导致JVM无法分配足够多的内存" => ("Java 无法分配所需内存", "降低实例内存上限，移除重复的 -Xmx 参数，并检查是否使用了适用于这台 Mac 的 Java。", "setup"),
            "Java虚拟机参数有误" => ("Java 无法识别启动参数", "检查实例和全局设置中的额外 JVM 参数。先恢复默认参数，再逐项重新启用。", "setup"),
            "Java版本过高" or "使用JDK" => ("Java 与当前加载器不兼容", "按实例要求选择 Java。旧加载器或模组可能不支持较新的 Java，请先核对各自的版本要求。", "java"),
            "使用OpenJ9" => ("当前组件不支持 OpenJ9", "选择与游戏版本匹配的 HotSpot 运行环境。", "java"),
            "Mod需要Java11" => ("模组与当前 Java 版本不匹配", "日志提到了 Java 11。请同时核对游戏、加载器和模组的要求，选择兼容的 Java 或模组版本。", "java"),
            "Java版本不兼容" => ("Java 版本不兼容", "检查实例要求的 Java 版本，并确认模组、加载器也支持所选的版本。", "java"),
            "显卡不支持OpenGL" or "显卡驱动不支持导致无法设置像素格式" or
            "Intel驱动不兼容导致EXCEPTION_ACCESS_VIOLATION" or "AMD驱动不兼容导致EXCEPTION_ACCESS_VIOLATION" or
            "Nvidia驱动不兼容导致EXCEPTION_ACCESS_VIOLATION" => ("图形环境初始化失败", "先停用光影和渲染模组，检查游戏要求的 OpenGL 版本和 macOS 兼容性。", "shaders"),
            "光影或资源包导致OpenGL1282错误" => ("渲染时出现 OpenGL 错误", "先停用最近启用的光影、资源包或渲染模组，再逐项排查兼容性。", "shaders"),
            "材质过大或显卡配置不足" => ("材质分辨率可能过高", "切换到默认资源包，或尝试分辨率较低的材质。", "packs"),
            "Mod文件被解压" => ("模组文件被解压", "检查模组目录。请保留原始 .jar，并把解压出来的同名目录暂时移出。", "mods"),
            "Mod名称包含特殊字符" => ("模组文件名无法识别", "检查最近添加的 .jar 文件名，优先使用英文字母、数字、点、短横线和下划线。", "mods"),
            "MixinBootstrap缺失" => ("缺少 Mixin 支持", "检查模组所要求的加载器和 MixinBootstrap 前置，选择与当前实例兼容的版本。", "mods"),
            "Mod重复安装" => ("检测到重复模组", "核对下列模组或模组列表中的重复项，同一模组仅启用一个兼容版本。", "mods"),
            "Mod缺少前置或MC版本错误" => ("模组缺少依赖或游戏版本不符", "查看模组所需的前置、游戏版本及加载器。补齐缺失的依赖，再重试。", "mods"),
            "Mod互不兼容" => ("模组之间或与游戏版本不兼容", "参照加载器给出的冲突信息，核对版本要求，暂时停用最近添加的模组。", "mods"),
            "ModMixin失败" => ("Mixin 注入失败", "检查下列模组与加载器、优化模组之间的版本兼容性。可逐个停用最近更新的模组以定位冲突。", "mods"),
            "确定Mod导致游戏崩溃" or "Mod初始化失败" => ("模组加载失败", "核对相关模组的版本和前置。先停用对应模组验证，再决定是否更新。", "mods"),
            "堆栈分析发现关键字" or "堆栈分析发现Mod名称" or "怀疑Mod导致游戏崩溃" => ("堆栈中发现可疑模组", "这些名称是排查线索。可逐个停用近期变更的模组，确认是否仍会崩溃。", "mods"),
            "Mod配置文件导致游戏崩溃" or "NightConfig的Bug" => ("模组配置读取失败", "先备份配置文件，再与正常运行时的还原点对比。检查格式或恢复对应模组的默认配置。", "history"),
            "Mod过多导致超出ID限制" => ("模组使用的 ID 超出上限", "检查最近添加的大型模组，逐个停用并验证。不要在缺少世界所需模组时保存进度。", "mods"),
            "Mod加载器报错" or "Fabric报错" or "Forge报错" => ("模组加载器报告错误", "检查下方信息及游戏日志中的第一条错误，核对加载器、游戏和模组版本。", "mods"),
            "Fabric报错并给出解决方案" => ("Fabric 给出了解决建议", "请核对下方来自 Fabric 的建议，确认相关模组及前置的版本。", "mods"),
            "OptiFine导致无法加载世界" or "OptiFine与Forge不兼容" => ("OptiFine 可能与当前环境不兼容", "核对 OptiFine 对应的游戏和 Forge 版本。先在副本中停用 OptiFine 进行验证。", "overview"),
            "ShadersMod与OptiFine同时安装" => ("Shaders Mod 与 OptiFine 功能冲突", "OptiFine 已支持光影，可先停用单独安装的 Shaders Mod。", "mods"),
            "低版本Forge与高版本Java不兼容" => ("Forge 与 Java 版本不兼容", "先核对 Forge 的 Java 版本要求，或在备份后更新到同一游戏版本下兼容的 Forge。", "java"),
            "版本Json中存在多个Forge" or "Forge安装不完整" => ("Forge 安装不完整或重复", "检查实例的加载器版本，备份后从实例概览修复游戏文件。", "overview"),
            "文件或内容校验失败" => ("文件校验失败", "检查是否重复添加了同一支持库或模组。备份后从实例概览修复游戏文件。", "overview"),
            "特定方块导致崩溃" or "特定实体导致崩溃" => ("世界中的实体或方块可能异常", "先备份世界，用新世界测试是否复现。若只有原世界受影响，请在副本中检查相关位置和模组。", "worlds"),
            "玩家手动触发调试崩溃" => ("检测到手动调试崩溃", "日志记录了手动触发的调试崩溃。如果是主动测试，可直接重新启动。", ""),
            "没有可用的分析文件" => ("未找到可用日志", "确认实例所在磁盘可用，再次启动后查看本次游戏输出。", ""),
            "极短的程序输出" => ("游戏很早就退出了", "输出不足以确定原因。检查游戏日志、实例文件和所选 Java。", "overview"),
            _ => ("暂时无法确定原因", "请查看游戏日志中最早出现的错误和异常堆栈，或对比上次正常运行后的变更。", "history")
        };
        // Keep excerpts plain, bounded and out of navigation targets. Short
        // console output can be arbitrary chat or credentials, not a mod name.
        var clues = reason == "极短的程序输出" ? [] : details
            .SelectMany(d => d.ReplaceLineEndings("\n").Split('\n')).Select(SafeDetail)
            .Where(d => d.Length != 0).Distinct().Take(8).ToArray();
        return new(title, suggestion, target, clues);
    }

    private static string SafeDetail(string text) {
        string value = SanitizeReportLine(new LogExportBackend.LineSanitizer(), text).Trim();
        if (value.Length > 320) value = value[..320] + "…";
        return new(value.Where(c => !char.IsControl(c) && c is not (>= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069')).ToArray());
    }

    private sealed class CrashLogs {
        private readonly Dictionary<string, string[]> inputs = new();
        public void Add(string name, string kind, string body, CancellationToken token) {
            string source = kind is "JVM 错误" or "崩溃报告" ? kind : name;
            if (inputs.ContainsKey(source)) return; // newest usable report first
            var sanitizer = new LogExportBackend.LineSanitizer();
            using var reader = new StringReader(body);
            var head = new List<string>();
            var tail = new Queue<string>();
            int headBudget = source == "游戏输出.log" ? 0 : 196608, tailBudget = 196608;
            while (reader.ReadLine() is { } line) {
                token.ThrowIfCancellationRequested();
                string clean = SanitizeReportLine(sanitizer, line);
                if (clean.Length is 0 or > 4096 || clean.Contains("[CHAT]", StringComparison.OrdinalIgnoreCase)) continue;
                if (headBudget >= clean.Length && head.Count < 1500) {
                    head.Add(clean);
                    headBudget -= clean.Length;
                } else {
                    headBudget = 0;
                    tail.Enqueue(clean);
                    tailBudget -= clean.Length;
                    while (tailBudget < 0 || tail.Count > 700) tailBudget += tail.Dequeue().Length;
                }
            }
            if (head.Count + tail.Count > 0) inputs[source] = [..head, ..tail];
        }

        public async Task<CrashFinding[]> Analyze(CancellationToken token) {
            string[] Lines(string key) => inputs.GetValueOrDefault(key) ?? [];
            try {
                // A malformed third-party stack trace must not hold the report
                // hostage. Each request runs in its own short-lived core process.
                var results = await Task.Run(() => LegacyCrashAnalyzer<object,object>.AnalyzeText(
                    Lines("游戏输出.log"), Lines("logs/latest.log"), Lines("logs/debug.log"), Lines("崩溃报告"), Lines("JVM 错误")
                ), token).WaitAsync(TimeSpan.FromSeconds(4), token);
                if (results.Count > 0) return results.Take(8).Select(item => ExplainCrash(item.Reason, item.Details)).ToArray();
            } catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) {
                return [new("部分日志无法分析", "请从游戏日志检查错误信息，或导出日志继续排查。", "", [])];
            }
            return [ExplainCrash("", [])];
        }
    }

    private static async Task<CrashAnalysis> DiagnoseCrash(CrashLogs logs, JObject input, CancellationToken token) {
        var findings = await logs.Analyze(token);
        string? baseline = null, warning = null;
        string[] changes = [];
        if (input["root"] != null && input.Value<bool?>("includeHistory") != false) {
            try {
                var healthy = ReadInstanceHistory(input).FirstOrDefault(point => point.Value<bool?>("healthy") == true);
                if (healthy != null && healthy.Value<string>("gameRoot") != InstanceDirectory(input)) {
                    warning = "最近正常运行时使用的游戏目录不同，无法可靠对比。";
                } else if (healthy != null) {
                    baseline = SafeDetail(healthy.Value<string>("label") ?? "最近正常运行");
                    if (healthy.Value<DateTime?>("created") is DateTime created)
                        baseline += " · " + created.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                    changes = RecentInstanceChanges(input,token).Take(30).Select(SafeDetail).ToArray();
                } else warning = "暂无正常运行的还原点，无法对比环境变更。";
            } catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) {
                warning = "暂时无法读取还原点或环境变更。";
            }
        }
        return new(findings, baseline, changes, warning);
    }
}
