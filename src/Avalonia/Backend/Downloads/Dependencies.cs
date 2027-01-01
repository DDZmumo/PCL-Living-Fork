// SPDX-License-Identifier: MPL-2.0
using PCLCS.Applications;

namespace PCLLF.Desktop.Backend;

public sealed class OpenModManagementException() : Exception("请先处理模组依赖，再重新启动。");

public static class Dependencies
{
    internal static DependencyReport Review(Instance game, string data, CancellationToken token, Version? java)
    {
        token.ThrowIfCancellationRequested();
        var folder = LibraryFiles.Child(data, "mods");
        if (!Directory.Exists(folder) || !Directory.EnumerateFiles(folder, "*.jar").Any()) return new([], [], false);
        return DependencyReview.Inspect(folder, game.LoaderKey, game.LoaderVersion,
            game.Version, java?.ToString() ?? game.Java.ToString(), token);
    }

    public static string Describe(DependencyReport report)
    {
        var lines = report.Issues.OrderByDescending(issue => issue.Error).Take(30).Select(issue => issue.Message);
        var summary = string.Join(Environment.NewLine, lines);
        if (report.Incomplete) summary = "部分模组的依赖信息不完整。" + Environment.NewLine + summary;
        if (string.IsNullOrWhiteSpace(summary))
            return report.Mods.Count == 0 ? "未发现启用的模组。" : "模组依赖检查完成。";
        return summary;
    }

    public static string Inspect(Instance game, CancellationToken token, bool fail = false, Version? java = null)
    {
        var report = Review(game, game.Data, token, java);
        var summary = Describe(report);
        if (fail && report.NeedsDecision) throw new InvalidDataException("模组依赖检查未通过。" + summary);
        return summary;
    }

    internal static async Task RequireDecision(DependencyReport report,
        Func<DependencyReport, CancellationToken, Task<DependencyAction>>? prompt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!report.NeedsDecision) return;
        // Command-line starts have no confirmation surface. Never silently approve.
        if (prompt == null) throw new InvalidDataException("模组依赖检查未通过。" + Describe(report));
        var choice = await prompt(report, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        switch (choice)
        {
            case DependencyAction.Continue: return;
            case DependencyAction.Manage: throw new OpenModManagementException();
            default: throw new OperationCanceledException(token);
        }
    }
}
