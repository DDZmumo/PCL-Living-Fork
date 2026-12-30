// Desktop locations moved from LF Java.cs and WindowsJavaDiscovery.cs, original repository LICENCE.
using MeloongCore;

namespace PCLCS.Platform;

public static class WindowsJavaLocations {
    /// <summary>
    /// 存在完整 Java 的文件夹列表。
    /// </summary>
    internal static IReadOnlyList<string> CandidateFolders(CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("当前平台没有 Windows Java 搜索目录。");
        List<string> folders = [
            Paths.AppData + @".minecraft\runtime\", // 这也是 PCL 下载 Java 的路径
            Paths.AppData + @".hmcl\java\",
            Paths.AppData + @"ATLauncher\runtimes\minecraft\",
            Paths.AppData + @"ModrinthApp\meta\java_versions\",
            Paths.AppData + @"PrismLauncher\java\",
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + @"\curseforge\minecraft\Install\runtime\",
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + @"\.jdks\",
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + @"\.sdkman\candidates\java\",
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + @"\.ftba\bin\runtime\",
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + @"\Packages\Microsoft.4297127D64EC6_8wekyb3d8bbwe\LocalCache\Local\runtime\",
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) + @"\Minecraft Launcher\runtime\",
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) + @"\Minecraft\runtime\",
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) + @"\Curse\Minecraft\Install\runtime\"
        ];
        string[] programFiles = [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetEnvironmentVariable("ProgramW6432") ?? ""];
        foreach (string root in programFiles.Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase)) {
            token.ThrowIfCancellationRequested();
            folders.AddRange(VendorDirectories.Select(vendor => Path.Combine(root, vendor)));
            folders.AddRange(DirectoryUtils.EnumerateDirectories(Path.Combine(root, "Microsoft"), searchPattern: "jdk-*"));
        }
        return folders.Select(f => {
            token.ThrowIfCancellationRequested();
            try {
                return PathUtils.ForCompare(f);
            } catch (Exception ex) {
                Logger.Warn(ex, $"Java 候选文件夹路径无效（{f}）");
                return null;
            }
        }).Where(f => f is not null).Cast<string>().ToList();
    }

    private static readonly string[] VendorDirectories = [
        "Java", "Eclipse Adoptium", "Eclipse Foundation", "AdoptOpenJDK", "Amazon Corretto",
        "Zulu", "Azul Systems", "BellSoft", "Semeru", "IBM Semeru"
    ];

    public static IEnumerable<string> DirectFolders(string? path, IEnumerable<string?> homes, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        foreach (string raw in (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) {
            token.ThrowIfCancellationRequested();
            string? directory = LocalDirectory(raw);
            if (directory is not null && File.Exists(Path.Combine(directory, "java.exe"))) yield return directory;
        }
        foreach (string? home in homes) {
            token.ThrowIfCancellationRequested();
            string? directory = LocalDirectory(home);
            if (directory is null) continue;
            string bin = Path.Combine(directory, "bin");
            if (File.Exists(Path.Combine(bin, "java.exe"))) yield return bin;
            else if (File.Exists(Path.Combine(directory, "java.exe"))) yield return directory;
        }
    }

    private static string? LocalDirectory(string? raw) {
        string? value = raw?.Trim(' ', '\t', '"');
        if (string.IsNullOrWhiteSpace(value)) return null;
        try {
            value = Environment.ExpandEnvironmentVariables(value);
            if (!Path.IsPathFullyQualified(value) || value.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            string full = Path.GetFullPath(value);
            if (full.Split(Path.DirectorySeparatorChar).Contains("WindowsApps", StringComparer.OrdinalIgnoreCase))
                return null;
            return full;
        } catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) {
            return null;
        }
    }
}
