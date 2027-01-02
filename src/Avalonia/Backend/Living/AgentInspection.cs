// SPDX-License-Identifier: MPL-2.0
using System.Text;
using System.Text.RegularExpressions;
using PCLCS;
using PCLLF.Agent.Core.Workspace;

namespace PCLLF.Desktop.Backend;

// Only inspect a selected instance on the user's explicit request. Reports stay local
// until the user reviews and adds one to the draft. Never pass model-supplied paths.
public enum InspectionKind { Errors, Mods, Folders }

public static class AgentInspection
{
    private const int ByteLimit = 128 * 1024;
    private static readonly string[] Markers = ["ERROR", "FATAL", "Exception", "Caused by:", "Error:", "Failed to", "Mixin apply"];
    private static readonly string[] Sensitive = ["token", "authorization", "bearer ", "password", "secret",
        "session id", "sessionid", "apikey", "api_key", "api-key", "cookie", "chat]", "[chat", "https://", "http://",
        "--username", "--uuid", "--xuid", "client_secret"];
    private static readonly Regex Personal = new(
        @"(?:(?:[a-z]:)?[\\/](?:home|users)[\\/][^\\/\r\n]+|[\w.+-]+@[\w.-]+|\b(?:\d{1,3}\.){3}\d{1,3}\b|\b[0-9a-f]{32,}\b|\b[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\b)",
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string Inspect(Instance game, InspectionKind kind, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (game.Isolated) LibraryFiles.Child(game.Root, "versions/" + LibraryFiles.Leaf(game.Id));
        if (AgentWorkspaceGuard.IsSensitivePath(game.Data) ||
            AgentWorkspaceGuard.IsSensitivePath(AgentWorkspaceGuard.ResolvePhysicalPath(game.Data)))
            throw new IOException("不能读取私密配置目录。");
        var result = new StringBuilder();
        result.AppendLine($"Minecraft {game.Version} · {game.Loader} · 需要 Java {game.Java}");
        switch (kind)
        {
            case InspectionKind.Errors:
                ReadErrors(game, result, ct);
                break;
            case InspectionKind.Mods:
                ListMods(game, result, ct);
                break;
            case InspectionKind.Folders:
                result.AppendLine(game.Isolated ? "使用独立实例目录" : "使用共享游戏目录");
                foreach (var name in new[] { "mods", "config", "resourcepacks", "shaderpacks", "saves", "logs", "crash-reports", "screenshots" })
                {
                    ct.ThrowIfCancellationRequested();
                    var folder = LibraryFiles.DataFolder(game, name);
                    if (!Directory.Exists(folder)) { result.AppendLine($"{name} · 未创建"); continue; }
                    int count = Directory.EnumerateFileSystemEntries(folder).Take(1001).Count();
                    result.AppendLine($"{name} · {(count > 1000 ? "1000+" : count)} 项");
                }
                break;
        }
        string text = result.ToString().Replace(game.Data, "<游戏目录>").Replace(game.Root, "<游戏根目录>").Trim();
        return Personal.Replace(text.Length <= 12000 ? text : text[..12000] + "\n…已截断", "<已隐藏>");
    }

    private static void ReadErrors(Instance game, StringBuilder output, CancellationToken ct)
    {
        var latest = LibraryFiles.Child(game.Data, "logs/latest.log");
        var crashes = LibraryFiles.DataFolder(game, "crash-reports");
        FileInfo? report = null;
        if (Directory.Exists(crashes))
        {
            foreach (var candidate in new DirectoryInfo(crashes).EnumerateFiles("crash-*.txt"))
            {
                ct.ThrowIfCancellationRequested();
                if (candidate.LinkTarget != null || AgentWorkspaceGuard.IsSensitivePath(candidate.FullName)) continue;
                if (report == null || candidate.LastWriteTimeUtc > report.LastWriteTimeUtc) report = candidate;
            }
        }
        bool found = false;
        var crash = report != null ? Extract(LibraryFiles.Child(crashes, report.Name), true) : [];
        var log = File.Exists(latest) ? Extract(latest, false) : [];
        ct.ThrowIfCancellationRequested();
        // Same analyzer as CrashReportService, using only the local bounded snapshots.
        // Do not include detector details, which may contain paths or private log lines.
        var reasons = LegacyCrashAnalyzer<object, object>.AnalyzeText([], log, [], crash, []);
        if (reasons.Count > 0) output.AppendLine("启动器分析 · " + string.Join("、", reasons.Take(6).Select(x => x.Reason)));
        if (!found) output.AppendLine("没有找到崩溃报告或 latest.log 中的错误行。");

        string[] Extract(string file, bool first)
        {
            ct.ThrowIfCancellationRequested();
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[(int)Math.Min(stream.Length, ByteLimit)];
            bool clipped = !first && stream.Length > buffer.Length;
            if (clipped) stream.Seek(-buffer.Length, SeekOrigin.End);
            int size = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            var sanitizer = new LogExportBackend.LineSanitizer();
            var raw = Encoding.UTF8.GetString(buffer, 0, size).ReplaceLineEndings("\n").Split('\n');
            // The cutoff can be inside a value, or just after a credential
            // header. Discard the partial line and its ambiguous continuation.
            // Feed the first complete heading to the sanitizer even if we omit it.
            int start = 0;
            if (clipped)
            {
                start = 1;
                while (start < raw.Length)
                {
                    ct.ThrowIfCancellationRequested();
                    var next = raw[start++];
                    sanitizer.Clean(next);
                    if (next.Length > 0 && !char.IsWhiteSpace(next[0])) break;
                }
            }
            var safe = raw.Skip(start).Select(sanitizer.Clean).ToArray();
            var lines = safe.Select(line => line.Trim())
                .Where(line => line.Length is > 0 and <= 500 && !line.Any(char.IsControl) &&
                    Markers.Any(m => line.Contains(m, StringComparison.OrdinalIgnoreCase)) &&
                    !Sensitive.Any(m => line.Contains(m, StringComparison.OrdinalIgnoreCase))).Distinct().TakeLast(12).ToArray();
            if (lines.Length == 0) return safe;
            found = true;
            output.AppendLine(first ? "最近的崩溃报告" : "latest.log 末尾的错误");
            foreach (var line in lines) output.AppendLine(line);
            return safe;
        }
    }

    private static void ListMods(Instance game, StringBuilder output, CancellationToken ct)
    {
        var mods = LibraryFiles.DataFolder(game, "mods");
        if (!Directory.Exists(mods)) { output.AppendLine("未发现模组目录。"); return; }
        var files = new DirectoryInfo(mods).EnumerateFiles().Where(file =>
            file.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
            file.Name.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase)).Take(1001).ToArray();
        if (files.Length > 1000) throw new IOException("模组超过 1000 个，请在版本设置中检查依赖。");
        var enabled = files.Count(f => f.Extension.Equals(".jar", StringComparison.OrdinalIgnoreCase));
        output.AppendLine($"启用 {enabled} 个模组，停用 {files.Length - enabled} 个。");
        if (files.Any(file => file.LinkTarget != null)) output.AppendLine("模组目录中含有符号链接，已跳过依赖检查。");
        else output.AppendLine(Dependencies.Inspect(game, ct));
        foreach (var file in files.OrderBy(f => f.Name).Take(80))
        {
            ct.ThrowIfCancellationRequested();
            output.AppendLine(file.Name.Replace('\n', ' ').Replace('\r', ' '));
        }
        if (files.Length > 80) output.AppendLine("仅列出前 80 个文件名。");
    }
}
