// SPDX-License-Identifier: MPL-2.0
using PCLCS.Applications;

namespace PCLLF.Desktop.Backend;

public static class Dependencies
{
    public static string Inspect(Instance game, CancellationToken token, bool fail = false, Version? java = null)
    {
        token.ThrowIfCancellationRequested();
        var folder = Path.Combine(game.Data, "mods");
        if (!Directory.Exists(folder) || !Directory.EnumerateFiles(folder, "*.jar").Any()) return "未发现启用的模组。";
        var report = DependencyReview.Inspect(folder, game.Fabric == null ? null : "fabric", game.Fabric,
            game.Version, java?.ToString() ?? game.Java.ToString(), token);
        var lines = report.Issues.OrderByDescending(issue => issue.Error).Take(30).Select(issue => issue.Message);
        var summary = string.Join(Environment.NewLine, lines);
        if (report.Incomplete) summary = "部分模组的依赖信息不完整。" + Environment.NewLine + summary;
        if (fail && report.NeedsDecision) throw new InvalidDataException("模组依赖检查未通过。" + summary);
        return string.IsNullOrWhiteSpace(summary) ? "模组依赖检查完成。" : summary;
    }
}
