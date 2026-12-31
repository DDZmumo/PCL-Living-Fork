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
    public bool SupportsTerracotta => Linux && Cpu == Architecture.X64;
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

    public IEnumerable<string> JavaCandidates(IEnumerable<string> registeredHomes)
    {
        bool Local(string path) => Path.IsPathFullyQualified(path) &&
            (!Windows || !path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith("//", StringComparison.Ordinal));
        var home = Environment.GetEnvironmentVariable("JAVA_HOME")?.Trim().Trim('"');
        if (home is { Length: > 0 } && Local(home)) yield return Path.Combine(home, "bin", JavaFile);
        foreach (var installation in registeredHomes.Where(Local))
            yield return Path.Combine(installation, "bin", JavaFile);
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var path = dir.Trim('"');
            // The macOS launcher stub can show a JDK installation prompt during discovery.
            if (Local(path) && !(Family == DesktopFamily.MacOS && Path.GetFullPath(path).TrimEnd('/') == "/usr/bin"))
                yield return Path.Combine(path, JavaFile);
        }

        string[] roots = Family switch {
            DesktopFamily.MacOS => ["/Library/Java/JavaVirtualMachines",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library/Java/JavaVirtualMachines")],
            DesktopFamily.Windows => new[] { "Java", "Microsoft", "Eclipse Adoptium", "Zulu", "BellSoft" }
                .Select(dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), dir)).ToArray(),
            _ => ["/usr/lib/jvm"]
        };
        foreach (string root in roots.Where(Directory.Exists))
        {
            string[] folders;
            try { folders = Directory.GetDirectories(root); }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { continue; }
            foreach (string dir in folders)
            {
                var jdk = Family == DesktopFamily.MacOS ? Path.Combine(dir, "Contents", "Home") : dir;
                yield return Path.Combine(jdk, "bin", JavaFile);
            }
        }
    }
}
