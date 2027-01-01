// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;

namespace PCLLF.Desktop.Platform;

public enum DesktopFamily { Linux, Windows, MacOS }

// A launch target describes the JVM we are going to run. It can be supplied
// explicitly in plan tests, independently of the OS running the test runner.
public sealed record DesktopTarget(DesktopFamily Family, Architecture Cpu)
{
    public static DesktopTarget Current { get; } = new(
        OperatingSystem.IsWindows() ? DesktopFamily.Windows :
        OperatingSystem.IsMacOS() ? DesktopFamily.MacOS :
        OperatingSystem.IsLinux() ? DesktopFamily.Linux : throw new PlatformNotSupportedException(),
        RuntimeInformation.ProcessArchitecture);

    public string Label => Family == DesktopFamily.MacOS ? "macOS" : Family.ToString();
    public bool Windows => Family == DesktopFamily.Windows;
    public bool Linux => Family == DesktopFamily.Linux;
    public char ClasspathSeparator => Windows ? ';' : ':';
    public string JavaFile => Windows ? "java.exe" : "java";
    public string JavaPathHint => Windows ? @"C:\Java\bin\java.exe" : "/path/to/bin/java";
    public string MinecraftOS => Family == DesktopFamily.MacOS ? "osx" : Windows ? "windows" : "linux";
    public string JavaOS => Family == DesktopFamily.MacOS ? "mac" : MinecraftOS;
    public string JavaArch => Cpu switch { Architecture.X64 => "x64", Architecture.Arm64 => "aarch64", _ => "unsupported" };
    public string Archive => Windows ? "zip" : "tar.gz";
    public bool SupportsTerracotta => (Linux || Windows) && Cpu == Architecture.X64;
    public bool SupportsGameTitle => Windows || Linux && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) &&
        File.Exists("/usr/bin/xdotool");
    public string TitleHelp => Windows ? "只修改本次启动的游戏窗口。支持 {date}、{time}。" :
        Linux ? "自定义游戏标题需要 X11 或 XWayland 及 xdotool。" : "此预览宿主尚未接入游戏窗口标题。";
    public string Session => Linux ? (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? Label) + "  ·  " +
        (Environment.GetCommandLineArgs().Contains("--wayland") ? "原生 Wayland" : "X11 / XWayland") :
        Label + "  ·  " + Cpu;
    public string NativeClassifier => "natives-" + (Family == DesktopFamily.MacOS ? "macos" : MinecraftOS) +
        (Cpu == Architecture.Arm64 ? "-arm64" : "");

    public bool MatchesArchitecture(string? value) => Cpu switch {
        Architecture.X64 => value is "x86_64" or "amd64" or "x64",
        Architecture.Arm64 => value is "aarch64" or "arm64",
        _ => false
    };

    public bool IncludesArtifact(string? path)
    {
        if (path == null) return true;
        var file = path[(path.LastIndexOf('/') + 1)..];
        var index = file.LastIndexOf("natives-", StringComparison.Ordinal);
        return index < 0 || index > 0 && file[index - 1] != '-' ||
            file.AsSpan(index).SequenceEqual(NativeClassifier + ".jar");
    }

    public IEnumerable<string> JavaCandidates(IEnumerable<string> registeredHomes, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        string? Local(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            string path = value.Trim().Trim('"');
            if (Windows) path = Environment.ExpandEnvironmentVariables(path);
            if (!Path.IsPathFullyQualified(path) || Windows && path.Length > 1 &&
                path[0] is '\\' or '/' && path[1] is '\\' or '/') return null;
            try
            {
                path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if (Windows && path.Split(Path.DirectorySeparatorChar).Contains("WindowsApps", StringComparer.OrdinalIgnoreCase)) return null;
                return path;
            }
            catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException) { return null; }
        }

        foreach (var value in registeredHomes.Prepend(Environment.GetEnvironmentVariable("JDK_HOME") ?? "")
            .Prepend(Environment.GetEnvironmentVariable("JAVA_HOME") ?? ""))
        {
            token.ThrowIfCancellationRequested();
            if (Local(value) is not { } home) continue;
            yield return string.Equals(Path.GetFileName(home), "bin", Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                ? Path.Combine(home, JavaFile) : Path.Combine(home, "bin", JavaFile);
        }
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            token.ThrowIfCancellationRequested();
            if (Local(dir) is not { } path) continue;
            // The macOS launcher stub can show a JDK installation prompt during discovery.
            if (Family != DesktopFamily.MacOS || path != "/usr/bin") yield return Path.Combine(path, JavaFile);
        }

        IEnumerable<string> roots = Family switch {
            DesktopFamily.MacOS => ["/Library/Java/JavaVirtualMachines",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library/Java/JavaVirtualMachines")],
            DesktopFamily.Windows => WindowsJavaRoots(),
            _ => ["/usr/lib/jvm"]
        };
        foreach (string root in roots)
        {
            token.ThrowIfCancellationRequested();
            if (Local(root) is not { } folder) continue;
            foreach (string dir in ChildDirectories(folder))
            {
                token.ThrowIfCancellationRequested();
                var jdk = Family == DesktopFamily.MacOS ? Path.Combine(dir, "Contents", "Home") : dir;
                yield return Path.Combine(jdk, "bin", JavaFile);
            }
        }
        if (Windows && OperatingSystem.IsWindows())
        {
            foreach (var root in WindowsLauncherRoots())
            {
                token.ThrowIfCancellationRequested();
                if (Local(root) is not { } folder) continue;
                foreach (var java in LauncherInstallations(folder, token)) yield return java;
            }
        }
    }

    private static string[] ChildDirectories(string root)
    {
        if (!Directory.Exists(root)) return [];
        try { return Directory.GetDirectories(root); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { return []; }
    }

    private static IEnumerable<string> WindowsJavaRoots()
    {
        string[] vendors = ["Java", "Microsoft", "Eclipse Adoptium", "Eclipse Foundation", "AdoptOpenJDK",
            "Amazon Corretto", "Zulu", "Azul Systems", "BellSoft", "Semeru", "IBM Semeru"];
        string[] locations = [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetEnvironmentVariable("ProgramW6432") ?? ""];
        foreach (string location in locations.Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var vendor in vendors) yield return Path.Combine(location, vendor);
    }

    private static IEnumerable<string> WindowsLauncherRoots()
    {
        var app = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        foreach (var folder in new[] { @".minecraft\runtime", @".hmcl\java", @"PrismLauncher\java",
            @"ModrinthApp\meta\java_versions", @"ATLauncher\runtimes\minecraft" })
            yield return Path.Combine(app, folder);
        yield return Path.Combine(user, ".jdks");
        yield return Path.Combine(user, @".sdkman\candidates\java");
        yield return Path.Combine(user, @"curseforge\minecraft\Install\runtime");
        yield return Path.Combine(local, @".ftba\bin\runtime");
        yield return Path.Combine(local, @"Packages\Microsoft.4297127D64EC6_8wekyb3d8bbwe\LocalCache\Local\runtime");
        yield return Path.Combine(programs, @"Minecraft Launcher\runtime");
        yield return Path.Combine(programs, @"Minecraft\runtime");
    }

    // Minecraft uses <component>/<platform>/<component>/bin. Restrict this
    // traversal to known launcher roots and installed JVMs, never game folders.
    private static IEnumerable<string> LauncherInstallations(string root, CancellationToken token, int depth = 3)
    {
        if (!Directory.Exists(root)) yield break;
        try { if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) yield break; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }
        string bin = Path.Combine(root, "bin");
        if (File.Exists(Path.Combine(bin, "java.exe")))
        {
            if (File.Exists(Path.Combine(bin, "server", "jvm.dll")) || File.Exists(Path.Combine(bin, "client", "jvm.dll")) ||
                File.Exists(Path.Combine(root, "jre", "bin", "server", "jvm.dll")) || File.Exists(Path.Combine(bin, "default", "jvm.dll")))
                yield return Path.Combine(bin, "java.exe");
            yield break;
        }
        if (depth <= 0) yield break;
        foreach (string dir in ChildDirectories(root))
        {
            token.ThrowIfCancellationRequested();
            foreach (var java in LauncherInstallations(dir, token, depth - 1)) yield return java;
        }
    }
}
