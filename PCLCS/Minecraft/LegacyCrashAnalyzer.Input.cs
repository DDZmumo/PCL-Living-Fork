// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.Linq;

namespace PCLCS;

public sealed partial class LegacyCrashAnalyzer<TInstance, TChanges>
    where TInstance : class where TChanges : class
{
    // The caller owns file discovery, time/size limits and redaction. This entry
    // point must never enumerate directories, create temporary files or open UI.
    private LegacyCrashAnalyzer() {
        Host = new();
        TempFolder = string.Empty;
    }

    /// <summary>Run the launcher's normal detectors over already sanitized snapshots.</summary>
    public static IReadOnlyList<(string Reason, string[] Details)> AnalyzeText(
        string[] output, string[] latest, string[] debug, string[] crash, string[] jvm) {
        var analyzer = new LegacyCrashAnalyzer<TInstance, TChanges>();
        string? Excerpt(string[] lines, int head, int tail) =>
            lines.Length == 0 ? null : analyzer.GetHeadTailLines(lines, head, tail);
        // Preserve the same source preference and head/tail windows as Prepare.
        // A line break between streams prevents two unrelated warnings merging.
        var runtime = Excerpt(output, 0, 500);
        var minecraft = Excerpt(latest.Length == 0 ? debug : latest, 1500, 500);
        analyzer.LogMc = runtime is null ? minecraft : minecraft is null ? runtime : runtime + "\n" + minecraft;
        analyzer.LogMcDebug = Excerpt(debug, 1000, 0);
        analyzer.LogCrash = Excerpt(crash, 300, 700);
        analyzer.LogHs = Excerpt(jvm, 200, 100);
        analyzer.Analyze();
        return analyzer.CrashReasons.Select(pair => (pair.Key.ToString(), pair.Value.ToArray())).ToArray();
    }
}
