// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    // Only well-known logs under the selected, validated versions/<id> directory.
    // Source and destination file names never come from an export request.
    private sealed record ReportFile(string Name, string Kind, long Size, long Modified);

    private static class ReportSource {
        // Darwin arm64, sys/stat.h. Inspect the opened file, not only its pathname.
        [StructLayout(LayoutKind.Explicit, Size = 144)]
        private struct Stat {
            [FieldOffset(4)] public ushort Mode;
            [FieldOffset(6)] public ushort Links;
            [FieldOffset(48)] public long Seconds;
            [FieldOffset(56)] public long Nanos;
        }
        [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "open")]
        private static extern int Open(string path, int flags);
        [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "fstat")]
        private static extern int Inspect(SafeFileHandle file, out Stat status);
        internal static FileStream? Read(string folder, string name, long start, long end, out long modified) {
            modified = 0;
            const int noFollowAny = 0x20000000, closeOnExec = 0x01000000, nonBlock = 4;
            var handle = new SafeFileHandle((IntPtr)Open(Under(folder, name), noFollowAny | closeOnExec | nonBlock), true);
            try {
                if (!handle.IsInvalid && Inspect(handle,out var status) == 0 &&
                    (status.Mode & 0xf000) == 0x8000 && status.Links == 1) {
                    modified = checked(status.Seconds * 1000 + status.Nanos / 1000000);
                    if (modified >= start && modified <= end)
                        return new FileStream(handle, FileAccess.Read, 65536, isAsync:false);
                }
            } catch {handle.Dispose();throw;}
            handle.Dispose();
            return null;
        }
    }

    private static readonly Regex HomeSegment = new(@"/Users/[^/\\\r\n""']+", RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(500));
    private static readonly Regex ReportBearer = new(@"(?i)\bBearer\s+[^\s""',;]+", RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(500));
    private static readonly Regex ReportLocalEndpoint = new(@"(?i)https?://127\.0\.0\.1:\d{1,5}(?:/[^\s<>""',;]*)?",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500));
    private static readonly Regex AgentSession = new(@"(?i)(authlibinjector\.yggdrasil\.prefetched|authlib-injector(?:-lf)?\.jar)=[^\s""',;]+",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500));
    private static string SanitizeReportLine(LogExportBackend.LineSanitizer sanitizer, string line) {
        try {
            string clean = HomeSegment.Replace(ReportBearer.Replace(sanitizer.Clean(line),"Bearer ***"),"/Users/***");
            return ReportLocalEndpoint.Replace(AgentSession.Replace(clean,"$1=***"), "http://127.0.0.1/***");
        } catch (RegexMatchTimeoutException) {return "［已隐藏超长记录］";}
    }

    private static async Task<object> RunReport(JObject input, CancellationToken token) {
        bool game = input.Value<bool>("game"), export = input.Value<bool>("export");
        List<ReportFile> files = [];
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long started = input.Value<long>("started");
        long? ended = input.Value<long?>("ended");
        int? code = input.Value<int?>("code");
        if (game && (started <= 0 || started > now || ended < started || ended > now))
            throw new IOException("找不到有效的游戏运行记录。");
        string id = game ? Name(input.Value<string>("id") ?? "") : "";
        string? folder = game && input["root"] != null ? InstanceDirectory(input) : null;
        bool diagnose = game && ended != null && !input.Value<bool>("manuallyStopped") && !input.Value<bool>("interrupted") &&
            (input.Value<bool>("crashed") || code != null && (code != 0 || !input.Value<bool>("reachedWindow")));
        var collected = diagnose ? new CrashLogs() : null;
        string? logs = null;
        using var bytes = new MemoryStream();
        using var zip = export ? new ZipArchive(bytes,ZipArchiveMode.Create,leaveOpen:true) : null;
        const int maxFile = 4 * 1024 * 1024;
        int remaining = 8 * 1024 * 1024;
        int skipped = 0, written = 0;
        async Task Write(string name,string body) {
            if (zip == null) return;
            written++;
            var sanitizer = new LogExportBackend.LineSanitizer();
            using var inputLines = new StringReader(body);
            await using var output = zip.CreateEntry(name,CompressionLevel.Fastest).Open();
            await using var writer = new StreamWriter(output,new UTF8Encoding(false),32768);
            while (inputLines.ReadLine() is { } line) {
                token.ThrowIfCancellationRequested();
                string clean = SanitizeReportLine(sanitizer, line);
                int length = Encoding.UTF8.GetByteCount(clean)+1;
                if (remaining < length) {skipped++;break;}
                remaining -= length;
                await writer.WriteLineAsync(clean.AsMemory(),token);
            }
        }
        if (export) {
            bool ready = input.Value<bool>("reachedWindow");
            string outcome = input.Value<bool>("interrupted") ? "状态未知" :
                input.Value<bool>("manuallyStopped") ? (ready ? "手动结束":"启动已取消") : input.Value<bool>("crashed") ? "游戏崩溃" :
                ended == null ? (ready ? "正在运行":"正在启动") : code == null || !ready ? "未启动" : code == 0 ? "正常关闭" : "非正常关闭";
            string summary = game ?
                $"实例  {id}\n游戏版本  {input.Value<string>("version")}\n状态  {outcome}\n开始  {DateTimeOffset.FromUnixTimeMilliseconds(started):u}\n" +
                (ended == null ? "" : $"结束  {DateTimeOffset.FromUnixTimeMilliseconds(ended.Value):u}\n") +
                (code == null ? "" : $"退出码  {code}\n") : "PCL Living Fork · macOS\n本次启动器任务记录";
            await Write(game ? "运行概况.txt":"说明.txt",summary + "\n导出时隐藏了常见凭据及用户路径。分享前请检查聊天记录、服务器地址和其他个人信息。");
        }
        if (input.Value<string>("output") is { Length:>0 } text) {
            string name = game ? "游戏输出.log":"启动器日志.log";
            files.Add(new(name,game ? "本次输出":"启动器日志",Encoding.UTF8.GetByteCount(text),ended ?? now));
            collected?.Add(name,"本次输出",text,token);
            await Write(name,text);
        }
        if (folder != null) {
            var identity = DirectoryBinding.Capture(folder);
            try {
                string path = Under(folder,"logs");
                if (Directory.Exists(path)) logs = path;
            } catch (IOException) { }
            var candidates = new List<(string Name,string Kind)> {("logs/latest.log","游戏日志"),("logs/debug.log","游戏日志")};
            foreach (var (directory,pattern,kind) in new[] {
                ("crash-reports", @"^crash-\d{4}-\d{2}-\d{2}_\d{2}\.\d{2}\.\d{2}-client(?:-\d+)?\.txt\z","崩溃报告"),
                ("",@"^hs_err_pid\d+\.log\z","JVM 错误")}) {
                try {
                    string source = directory == "" ? folder:Under(folder,directory);
                    if (!Directory.Exists(source)) continue;
                    foreach (var path in Directory.EnumerateFiles(source).Take(2048)
                             .Where(x => Regex.IsMatch(Path.GetFileName(x),pattern,RegexOptions.CultureInvariant))
                             .OrderByDescending(File.GetLastWriteTimeUtc).Take(4))
                        candidates.Add((Path.Combine(directory,Path.GetFileName(path)),kind));
                } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {skipped++;}
            }
            foreach (var (name,kind) in candidates) {
                token.ThrowIfCancellationRequested();
                identity.Verify();
                try {
                    using var file = ReportSource.Read(folder,name,started,ended ?? now,out long modified);
                    if (file == null) continue;
                    long length = file.Length;
                    files.Add(new(name,kind,length,modified));
                    if (!export && !diagnose) continue;
                    // Never take a line fragment out of a folded credential. Skip
                    // oversized files as a unit rather than copying an unsafe tail.
                    if (length > maxFile || length > remaining) {skipped++;continue;}
                    var snapshot = new byte[(int)length];
                    await file.ReadExactlyAsync(snapshot,token);
                    var body = new UTF8Encoding(false,true).GetString(snapshot);
                    if (body.Contains('\0')) {skipped++;continue;}
                    body = body.TrimStart('\ufeff');
                    collected?.Add(name,kind,body,token);
                    await Write(name,body);
                } catch (Exception e) when (e is IOException or UnauthorizedAccessException or DecoderFallbackException) {
                    skipped++;
                }
            }
            identity.Verify();
        }
        if (export && written <= 1)
            throw new IOException("没有可导出的日志。");
        var analysis = collected == null ? null : await DiagnoseCrash(collected,input,token);
        if (analysis != null) await Write("崩溃分析.txt",analysis.ToReport());
        zip?.Dispose();
        if (bytes.Length > 10*1024*1024) throw new IOException("日志压缩包过大。");
        return new {files, logs, skipped, analysis, archive = export ? bytes.ToArray() : null};
    }
}
