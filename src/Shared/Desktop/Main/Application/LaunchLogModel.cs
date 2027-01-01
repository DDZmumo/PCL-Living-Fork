// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace PCL;

/// <summary>What a stretch of a log line is, so each part can take its own colour.</summary>
internal enum LaunchLogTone : byte
{
    Text, Muted, Time, Thread, Source,
    LevelInfo, LevelWarn, LevelError, LevelDebug,
    Warn, Error, Debug, Stack, Launcher, Notice
}

internal readonly record struct LaunchLogSpan(int Start, int Length, LaunchLogTone Tone);

/// <summary>The kinds of line the log can be filtered by.</summary>
[Flags]
internal enum LaunchLogKind
{
    None = 0, Info = 1, Warn = 2, Error = 4, Debug = 8, Launcher = 16,
    All = Info | Warn | Error | Debug | Launcher
}

/// <summary>One line of the log, split into coloured parts once, off the UI thread.</summary>
internal sealed class LaunchLogLine
{
    internal LaunchLogLine(string text, LaunchLogSpan[] spans, int prefixLength, LaunchLogKind kind)
    {
        Text = text;
        Spans = spans;
        PrefixLength = prefixLength;
        Kind = kind;
    }

    internal string Text { get; }
    internal long ArrivedAt { get; set; }
    internal long Sequence { get; set; }
    internal LaunchLogSpan[] Spans { get; }
    /// <summary>The time, thread, level and logger before the message: wrapped text never runs back under them.</summary>
    internal int PrefixLength { get; }
    internal LaunchLogKind Kind { get; }
    public override string ToString() => Text;
}

/// <summary>
/// Splits Minecraft and launcher output into its parts: the time, the thread and level, the logger, the message, stack
/// frames, and the launcher's own lines. Anything it does not recognise stays plain text.
/// </summary>
internal static class LaunchLogParser
{
    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;
    // [12:34:56] [Render thread/INFO]: …   [12:34:56.789] [main/WARN] [mixin/]: …   (Forge names the logger in brackets.)
    private static readonly Regex GameLine = new(
        @"^(?<time>\[\d{1,2}:\d{2}:\d{2}(?:[.,]\d{1,3})?\])\s*(?<head>\[(?<thread>[^\]]*?)/(?<level>[A-Z]{3,7})\])(?<source>\s*(?:\[[^\]]*\]|\([^)]*\)))?(?<colon>\s*:)?",
        Options);
    // 2013-04-13 12:34:56 [INFO] [Minecraft-Client] … (before 1.7)
    private static readonly Regex OldLine = new(
        @"^(?<time>\d{4}-\d{2}-\d{2} \d{1,2}:\d{2}:\d{2})\s+(?<head>\[(?<level>[A-Z]{3,7})\])(?<source>\s*\[[^\]]*\])?(?<colon>\s*:)?",
        Options);
    // The launcher's own lines: "[12:34:56] 文本".
    private static readonly Regex LauncherLine = new(@"^(?<time>\[\d{1,2}:\d{2}:\d{2}\])\s(?!\s*\[[^\]]*/[A-Z]{3,7}\])", Options);
    private static readonly Regex StackLine = new(
        @"^(?:\s+at\s|\s*\.\.\.\s\d+\s(?:more|common frames omitted)|\s*Caused by:|\s*Suppressed:|Exception in thread\s|(?:[A-Za-z_$][\w$]*\.)+[A-Z][\w$]*(?:Exception|Error|Throwable)(?::|$))",
        Options);

    /// <summary>
    /// Splits a batch into lines. <paramref name="lastGameKind"/> carries the kind of the last game line across batches:
    /// a stack frame or an unmarked line belongs to the line it continues.
    /// </summary>
    internal static LaunchLogLine[] ParseBatch(string batch, ref LaunchLogKind lastGameKind)
    {
        if (string.IsNullOrEmpty(batch)) return [];
        string[] raw = batch.Split('\n');
        var lines = new List<LaunchLogLine>(raw.Length);
        for (int index = 0; index < raw.Length; index++) {
            string text = raw[index].TrimEnd('\r');
            // The batch ends with a line break; the empty tail is not a line.
            if (text.Length == 0 && index == raw.Length - 1) continue;
            lines.Add(Parse(text, ref lastGameKind));
        }
        return lines.ToArray();
    }

    internal static LaunchLogLine Parse(string text)
    {
        LaunchLogKind last = LaunchLogKind.Info;
        return Parse(text, ref last);
    }

    private static LaunchLogLine Parse(string text, ref LaunchLogKind lastGameKind)
    {
        var spans = new List<LaunchLogSpan>(8);
        Match match = GameLine.Match(text);
        if (!match.Success) match = OldLine.Match(text);
        if (match.Success) {
            string level = match.Groups["level"].Value;
            (LaunchLogTone label, LaunchLogTone message) = Level(level);
            Add(spans, match.Groups["time"], LaunchLogTone.Time);
            Group head = match.Groups["head"], levelGroup = match.Groups["level"];
            // "[thread/" and "]" frame the level, which carries the level's colour.
            Add(spans, head.Index, levelGroup.Index - head.Index, LaunchLogTone.Thread);
            Add(spans, levelGroup.Index, levelGroup.Length, label);
            Add(spans, levelGroup.Index + levelGroup.Length, head.Index + head.Length - levelGroup.Index - levelGroup.Length, LaunchLogTone.Thread);
            Add(spans, match.Groups["source"], LaunchLogTone.Source);
            Add(spans, match.Groups["colon"], LaunchLogTone.Muted);
            int rest = Prefix(text, match.Index + match.Length);
            if (rest < text.Length) Add(spans, rest, text.Length - rest, message);
            lastGameKind = Kind(label);
            return new LaunchLogLine(text, spans.ToArray(), rest, lastGameKind);
        }
        match = LauncherLine.Match(text);
        if (match.Success) {
            Add(spans, match.Groups["time"], LaunchLogTone.Time);
            int rest = Prefix(text, match.Index + match.Length);
            if (rest < text.Length) Add(spans, rest, text.Length - rest, LaunchLogTone.Launcher);
            return new LaunchLogLine(text, spans.ToArray(), rest, LaunchLogKind.Launcher);
        }
        LaunchLogTone? notice = Notice(text);
        if (notice is { } noticeTone) {
            spans.Add(new LaunchLogSpan(0, text.Length, noticeTone));
            return new LaunchLogLine(text, spans.ToArray(), 0, LaunchLogKind.Launcher);
        }
        // Stack frames and unmarked output belong to the game line they follow.
        if (StackLine.IsMatch(text)) {
            spans.Add(new LaunchLogSpan(0, text.Length, LaunchLogTone.Stack));
            if (lastGameKind is LaunchLogKind.Info or LaunchLogKind.Debug) lastGameKind = LaunchLogKind.Error;
        }
        return new LaunchLogLine(text, spans.ToArray(), 0, lastGameKind);
    }

    // The prefix runs on over the spaces after it, so the message starts at its first letter.
    private static int Prefix(string text, int end)
    {
        while (end < text.Length && text[end] == ' ') end++;
        return end;
    }

    private static LaunchLogKind Kind(LaunchLogTone label) => label switch {
        LaunchLogTone.LevelWarn => LaunchLogKind.Warn,
        LaunchLogTone.LevelError => LaunchLogKind.Error,
        LaunchLogTone.LevelDebug => LaunchLogKind.Debug,
        _ => LaunchLogKind.Info
    };

    private static (LaunchLogTone Label, LaunchLogTone Message) Level(string level) => level switch {
        "WARN" or "WARNING" => (LaunchLogTone.LevelWarn, LaunchLogTone.Warn),
        "ERROR" or "FATAL" or "SEVERE" => (LaunchLogTone.LevelError, LaunchLogTone.Error),
        "DEBUG" or "TRACE" or "FINE" or "FINER" or "FINEST" => (LaunchLogTone.LevelDebug, LaunchLogTone.Debug),
        _ => (LaunchLogTone.LevelInfo, LaunchLogTone.Text)
    };

    // The lines the launcher and this window write themselves, without a time.
    private static LaunchLogTone? Notice(string text)
    {
        if (text.StartsWith('［')) return LaunchLogTone.Muted;
        if (text.StartsWith("启动失败", StringComparison.Ordinal)) return LaunchLogTone.LevelError;
        if (text.StartsWith("启动已取消", StringComparison.Ordinal)) return LaunchLogTone.LevelWarn;
        if (text.StartsWith("正在启动 ", StringComparison.Ordinal) || text.StartsWith("Minecraft 启动成功", StringComparison.Ordinal) ||
            text.StartsWith("Minecraft 日志监控已结束", StringComparison.Ordinal)) return LaunchLogTone.Notice;
        return null;
    }

    private static void Add(List<LaunchLogSpan> spans, Group group, LaunchLogTone tone)
    {
        if (group.Success) Add(spans, group.Index, group.Length, tone);
    }

    private static void Add(List<LaunchLogSpan> spans, int start, int length, LaunchLogTone tone)
    {
        if (length > 0) spans.Add(new LaunchLogSpan(start, length, tone));
    }
}

// Keep the filter semantics and retention bounds identical in both renderers.
internal static class LaunchLogDisplay
{
    internal const int DisplayLimit = 384 * 1024;
    internal const int LineLimit = 6000;
    internal const int UpdateMilliseconds = 160;
    internal static readonly LaunchLogKind[] Kinds =
        [LaunchLogKind.Info, LaunchLogKind.Warn, LaunchLogKind.Error, LaunchLogKind.Debug, LaunchLogKind.Launcher];

    internal static int KindIndex(LaunchLogKind kind) => kind switch {
        LaunchLogKind.Warn => 1, LaunchLogKind.Error => 2, LaunchLogKind.Debug => 3, LaunchLogKind.Launcher => 4, _ => 0
    };

    internal static string KindName(LaunchLogKind kind) => kind switch {
        LaunchLogKind.Warn => "警告", LaunchLogKind.Error => "错误", LaunchLogKind.Debug => "调试", LaunchLogKind.Launcher => "启动器", _ => "信息"
    };

    internal static LaunchLogKind Toggle(LaunchLogKind current, LaunchLogKind choice)
    {
        if (choice == LaunchLogKind.All) return LaunchLogKind.All;
        var next = current == LaunchLogKind.All ? choice : current ^ choice;
        return next == LaunchLogKind.None ? LaunchLogKind.All : next;
    }
}
