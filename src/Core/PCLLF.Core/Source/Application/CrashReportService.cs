// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS.Applications;

public enum CrashSource { Output, Latest, Debug, Crash, Jvm }
public sealed record CrashAnalysisResult(CrashSource Source, int Lines, IReadOnlyList<string> Reasons);

public static class CrashReportService {
    public static async Task<CrashAnalysisResult> AnalyzeAsync(string path, CrashSource source, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(source)) throw new ArgumentOutOfRangeException(nameof(source));
        const int maxBytes = 16 * 1024 * 1024;
        string full = Path.GetFullPath(path);
        if ((File.GetAttributes(full) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("请选择普通日志文件。");
        using var input = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length is <= 0 or > maxBytes) throw new InvalidDataException("日志为空或超过 16 MiB。");
        byte[] data = new byte[input.Length];
        await input.ReadExactlyAsync(data, token).ConfigureAwait(false);
        using var reader = new StreamReader(new MemoryStream(data, writable: false), Encoding.UTF8, true);
        var sanitizer = new LogExportBackend.LineSanitizer();
        var cleaned = new List<string>();
        while (reader.ReadLine() is { } line) {
            token.ThrowIfCancellationRequested();
            if (line.Length > 65536 || cleaned.Count >= 200000) throw new InvalidDataException("日志行过长或行数超限。");
            cleaned.Add(sanitizer.Clean(line));
        }
        string[] From(CrashSource expected) => source == expected ? cleaned.ToArray() : [];
        var result = LegacyCrashAnalyzer<object, object>.AnalyzeText(From(CrashSource.Output), From(CrashSource.Latest),
            From(CrashSource.Debug), From(CrashSource.Crash), From(CrashSource.Jvm));
        token.ThrowIfCancellationRequested();
        return new(source, cleaned.Count, result.Select(item => item.Reason).ToArray());
    }
}
