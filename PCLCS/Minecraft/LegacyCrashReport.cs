// SPDX-License-Identifier: MPL-2.0
// Crash file selection and archive names adapted from LF ModCrash, original repository LICENCE.
using System.Text;
using MeloongCore;
using ArchiveEntry = PCLCS.LogExportBackend.ArchiveEntry;

namespace PCLCS;

/// <summary>One analysis result. No view, dialog, process or temporary export is created on delivery.</summary>
public sealed class LegacyCrashReport<TChanges> where TChanges : class
{
    private readonly KeyValuePair<string, string[]>? directFile;
    private readonly string[] sources;
    private readonly string tempFolder;
    private readonly Func<int>? newUuid;
    private readonly Func<string, char, string> filterUserName;
    private readonly Func<string, char, string>? filterAccessToken;

    public string Summary { get; }
    public TChanges? RecentChanges { get; }
    public string? RecentText { get; }
    public bool HasRestorePoint { get; }
    public bool HasOutput => directFile.HasValue;

    internal LegacyCrashReport(string summary, TChanges? recentChanges, string? recentText, bool hasRestorePoint,
        KeyValuePair<string, string[]>? directFile, string[] sources, string tempFolder, Func<int>? newUuid,
        Func<string, char, string> filterUserName, Func<string, char, string>? filterAccessToken)
    {
        Summary = summary;
        RecentChanges = recentChanges;
        RecentText = recentText;
        HasRestorePoint = hasRestorePoint;
        this.directFile = directFile;
        this.sources = sources;
        this.tempFolder = tempFolder;
        this.newUuid = newUuid;
        this.filterUserName = filterUserName;
        this.filterAccessToken = filterAccessToken;
    }

    private string NextId() => newUuid?.Invoke().ToString() ?? Guid.NewGuid().ToString("N");

    public string? ResolveOutputPath()
    {
        if (directFile is not { } output) return null;
        if (FileUtils.Exists(output.Key)) return output.Key;
        string path = Path.Combine(tempFolder, $"Crash-output-{NextId()}.txt");
        FileUtils.Write(path, LogExportBackend.RedactSecrets(MaskIdentity(string.Join("\r\n", output.Value), '*')));
        return path;
    }

    private string MaskIdentity(string text, char mask)
    {
        if (filterAccessToken is not null) text = filterAccessToken(text, mask);
        return filterUserName(text, '*');
    }

    /// <summary>Writes the legacy archive through the shared redacting, atomic log exporter.</summary>
    public Task<LogExportResult> ExportAsync(string destination, IEnumerable<string>? extraFiles = null,
        CancellationToken cancellation = default)
    {
        // Previously each source wrote to the same staging directory, so the
        // last occurrence of a name won. Keep that rule without staging raw text.
        var entries = new Dictionary<string, ArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        void Include(string path)
        {
            if (!FileUtils.Exists(path)) return;
            string name = PathUtils.GetLastPart(path);
            Encoding? encoding = null;
            switch (name)
            {
                case LauncherRuntimePaths.LatestLaunchScriptName:
                case "LatestLaunch.bat": name = "启动脚本.bat"; break;
                case LauncherRuntimePaths.LatestLogName:
                case "Log1.txt": name = "PCL 启动器日志.txt"; encoding = Encoding.UTF8; break;
                case "RawOutput.log": name = "游戏崩溃前的输出.txt"; encoding = Encoding.UTF8; break;
            }
            char mask = name == "启动脚本.bat" ? 'F' : '*';
            entries[name] = new(name, Source: path) {
                ReadText = () => MaskIdentity(FileUtils.ReadAsString(path, encoding), mask)
            };
        }

        if (!cancellation.IsCancellationRequested)
        {
            foreach (string path in sources) Include(path);
            if (RecentText is not null)
            {
                string name = $"RecentEnvironmentChanges-{NextId()}.txt";
                entries[name] = new(name) { ReadText = () => MaskIdentity(RecentText, '*') };
            }
            if (extraFiles is not null)
                foreach (string path in extraFiles) Include(path);
        }
        return LogExportBackend.WriteArchiveAsync(destination, entries.Values.ToArray(), "错误报告已导出！", cancellation);
    }
}
