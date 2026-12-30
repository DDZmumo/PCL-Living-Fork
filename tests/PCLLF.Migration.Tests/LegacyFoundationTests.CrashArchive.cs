// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using PCLCS;

internal static partial class LegacyFoundationTests
{
    private static void CrashArchive(string root)
    {
        string game = Directory.CreateDirectory(Path.Combine(root, "游戏", "versions", "测试 版")).FullName;
        Directory.CreateDirectory(Path.Combine(game, "crash-reports"));
        string task = Path.Combine(root, "分析 暂存");
        var changes = new object();
        var context = new LegacyCrashHost<object, object> {
            RequestTaskTempFolder = () => task,
            NewUuid = () => 17,
            BuildRecentChanges = _ => changes,
            HasBaseline = item => ReferenceEquals(item, changes),
            AppendRecentAnalysis = (summary, _) => summary + " recent",
            ChangesText = (_, limit) => limit == 200 ? "change-record private-marker" : throw new Exception("Wrong change limit"),
            FilterAccessToken = (text, mask) => text.Replace("private-marker", new string(mask, 5))
        };
        var analyzer = new LegacyCrashAnalyzer<object, object>(context, new());
        var lines = new List<string> { "Java startup", "java.lang.OutOfMemoryError", "Authorization: Bearer placeholder" };
        analyzer.Collect(game, lines);
        Assert(lines.Count == 0 && analyzer.Prepare(), "captured output was not consumed by the analyzer");
        analyzer.Analyze();
        var report = analyzer.BuildReport(false);
        Assert(report.Summary.Contains("内存") && report.Summary.EndsWith(" recent") &&
            report.HasOutput && report.HasRestorePoint && ReferenceEquals(report.RecentChanges, changes), "headless report lost classification or restore point");
        Assert(!Directory.EnumerateFiles(root, "RecentEnvironmentChanges*.*", SearchOption.AllDirectories).Any(),
            "merely reading the result wrote raw environment changes");
        string raw = report.ResolveOutputPath()!;
        Assert(!File.ReadAllText(raw).Contains("placeholder"), "stored runtime output retained credentials");
        string script = Path.Combine(root, LauncherRuntimePaths.LatestLaunchScriptName);
        string log = Path.Combine(root, LauncherRuntimePaths.LatestLogName);
        File.WriteAllText(script, "launch private-marker");
        File.WriteAllText(log, @"log C:\Users\sample-user\root private-marker");
        string destination = Path.Combine(root, "输出", "错误报告.zip");
        var result = report.ExportAsync(destination, [script, log, log, Path.Combine(root, "missing.txt")]).GetAwaiter().GetResult();
        Assert(result.Success && result.FilePath == destination, "export did not publish the selected archive");
        using (var archive = ZipFile.OpenRead(destination))
        {
            string Read(string name)
            {
                using var reader = new StreamReader(archive.GetEntry(name)!.Open());
                return reader.ReadToEnd();
            }
            Assert(archive.Entries.Count == 4, "missing files, duplicate selections, or staging debris were exported");
            Assert(Read("启动脚本.bat") == "launch FFFFF", "launch-script masking changed");
            Assert(Read("RecentEnvironmentChanges-17.txt") == "change-record *****", "recent changes bypassed redaction");
            string launcher = Read("PCL 启动器日志.txt");
            Assert(!launcher.Contains("sample-user") && !launcher.Contains("private-marker"), "launcher log exposed identity");
            string output = Read("游戏崩溃前的输出.txt");
            Assert(output.Contains("OutOfMemoryError") && !output.Contains("placeholder"), "runtime output lost diagnosis or exposed credentials");
        }
        Assert(report.ExportAsync(destination).GetAwaiter().GetResult().Success, "re-export failed");
        using (var archive = ZipFile.OpenRead(destination))
            Assert(archive.Entries.Count == 2 && archive.GetEntry("启动脚本.bat") is null, "previous extra files leaked into a new request");
        var importer = new LegacyCrashAnalyzer<object, object>(new() { RequestTaskTempFolder = () => Path.Combine(root, "import") });
        importer.Import(destination);
        Assert(importer.Prepare(), "the launcher's own exported archive could not be imported");
        importer.Analyze();
        Assert(importer.BuildReport(true).Summary.Contains("内存"), "archive import changed the classification");
    }

    private static void CrashArchiveFailure(string root)
    {
        string task = Path.Combine(root, "task");
        var context = new LegacyCrashHost<object, object> {
            RequestTaskTempFolder = () => task,
            BuildRecentChanges = _ => throw new IOException("history unavailable")
        };
        var analyzer = new LegacyCrashAnalyzer<object, object>(context, new());
        var empty = analyzer.BuildReport(false);
        Assert(!empty.HasRestorePoint && !empty.HasOutput && empty.ResolveOutputPath() is null &&
            !string.IsNullOrWhiteSpace(empty.Summary), "history failure prevented a usable report");
        string destination = Path.Combine(root, "report.zip");
        string source = Path.Combine(root, "source.txt");
        File.WriteAllText(destination, "prior archive");
        File.WriteAllText(source, "fixture payload");
        void Unchanged(LogExportResult result)
        {
            Assert(!result.Success && result.FilePath is null && File.ReadAllText(destination) == "prior archive" &&
                !Directory.EnumerateFiles(root, "*.tmp").Any(), "unsuccessful export changed the destination or leaked a temporary file");
        }

        Unchanged(empty.ExportAsync(destination).GetAwaiter().GetResult());
        Unchanged(empty.ExportAsync(destination, [source], new CancellationToken(true)).GetAwaiter().GetResult());
        Unchanged(empty.ExportAsync(destination, [destination]).GetAwaiter().GetResult());
        using var cancellation = new CancellationTokenSource();
        context.FilterAccessToken = (text, _) => { cancellation.Cancel(); return text; };
        var canceled = analyzer.BuildReport(false);
        Unchanged(canceled.ExportAsync(destination, [source], cancellation.Token).GetAwaiter().GetResult());
        Assert(cancellation.IsCancellationRequested, "cancellation path never read the real input");
        context.FilterAccessToken = (_, _) => throw new IOException("masking unavailable");
        Unchanged(analyzer.BuildReport(false).ExportAsync(destination, [source]).GetAwaiter().GetResult());
    }
}
