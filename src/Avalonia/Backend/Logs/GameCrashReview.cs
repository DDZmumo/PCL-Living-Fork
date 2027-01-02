// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Desktop.Backend;

public enum CrashHint { Memory, Options, Java, Graphics, Mods, Duplicate, Dependencies, Loader, Config, Content, World, Debug }

/// <summary>Only the last run's journal is eligible. Neither log lines nor detector details reach the view.</summary>
public sealed record GameCrashReview(int Read, int Skipped, IReadOnlyList<CrashHint> Hints)
{
    public static async Task<GameCrashReview?> TryReadAsync(ILogExportBackend journal, GameRunInfo selected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool Current()
        {
            var run = journal.ReadLastGameRun();
            return run.StartedAt == selected.StartedAt && run.EndedAt == selected.EndedAt &&
                run.Outcome == selected.Outcome && run.InstanceName == selected.InstanceName &&
                run.ExitCode == selected.ExitCode && run.GameVersion == selected.GameVersion &&
                run.Files.SequenceEqual(selected.Files);
        }
        if (selected.Outcome is not (GameRunOutcome.Crashed or GameRunOutcome.Abnormal) || !Current()) return null;
        var hints = new List<CrashHint>();
        var seen = new HashSet<CrashSource>();
        int read = 0, skipped = 0;
        foreach (var file in selected.Files)
        {
            token.ThrowIfCancellationRequested();
            CrashSource? source = (file.Kind, file.Name) switch
            {
                ("游戏日志", "latest.log") => CrashSource.Latest,
                ("游戏日志", "debug.log") => CrashSource.Debug,
                ("游戏输出", _) => CrashSource.Output,
                ("崩溃报告", _) => CrashSource.Crash,
                ("JVM 错误日志", _) => CrashSource.Jvm,
                _ => null
            };
            if (source == null) continue;
            // The journal orders JVM reports newest first. Limit the total work to five bounded inputs.
            if (!seen.Add(source.Value)) { skipped++; continue; }
            try
            {
                var info = new FileInfo(file.FullPath);
                if (!info.Exists || info.Length != file.Size || info.LastWriteTime != file.Modified ||
                    info.Directory?.LinkTarget != null || info.LinkTarget != null)
                {
                    skipped++;
                    continue;
                }
                var analysis = await CrashReportService.AnalyzeAsync(file.FullPath, source.Value, token).ConfigureAwait(false);
                read++;
                foreach (var reason in analysis.Reasons)
                    if (Hint(reason) is { } hint && !hints.Contains(hint)) hints.Add(hint);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or
                ArgumentException or InvalidOperationException or NotSupportedException or TimeoutException)
            { skipped++; }
        }
        token.ThrowIfCancellationRequested();
        return Current() ? new(read, skipped, hints) : null;
    }

    private static CrashHint? Hint(string reason) => reason switch
    {
        "内存不足" or "使用32位Java导致JVM无法分配足够多的内存" => CrashHint.Memory,
        "Java虚拟机参数有误" => CrashHint.Options,
        "Java版本不兼容" or "Java版本过高" or "使用JDK" or "使用OpenJ9" or "Mod需要Java11" or
            "低版本Forge与高版本Java不兼容" => CrashHint.Java,
        "光影或资源包导致OpenGL1282错误" or "材质过大或显卡配置不足" or "显卡不支持OpenGL" or
            "显卡驱动不支持导致无法设置像素格式" or "Intel驱动不兼容导致EXCEPTION_ACCESS_VIOLATION" or
            "AMD驱动不兼容导致EXCEPTION_ACCESS_VIOLATION" or "Nvidia驱动不兼容导致EXCEPTION_ACCESS_VIOLATION" => CrashHint.Graphics,
        "Mod重复安装" => CrashHint.Duplicate,
        "Mod缺少前置或MC版本错误" or "MixinBootstrap缺失" or "Mod互不兼容" or "OptiFine与Forge不兼容" or
            "ShadersMod与OptiFine同时安装" => CrashHint.Dependencies,
        "Mod加载器报错" or "Forge报错" or "Fabric报错" or "Fabric报错并给出解决方案" or
            "版本Json中存在多个Forge" or "Forge安装不完整" => CrashHint.Loader,
        "Mod配置文件导致游戏崩溃" or "NightConfig的Bug" => CrashHint.Config,
        "Mod文件被解压" or "Mod名称包含特殊字符" or "ModMixin失败" or "Mod初始化失败" or "Mod过多导致超出ID限制" or
            "怀疑Mod导致游戏崩溃" or "确定Mod导致游戏崩溃" or "堆栈分析发现Mod名称" => CrashHint.Mods,
        "文件或内容校验失败" => CrashHint.Content,
        "特定方块导致崩溃" or "特定实体导致崩溃" or "OptiFine导致无法加载世界" => CrashHint.World,
        "玩家手动触发调试崩溃" => CrashHint.Debug,
        _ => null
    };
}
