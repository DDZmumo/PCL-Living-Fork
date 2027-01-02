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
    public bool SupportsTerracotta => Family == DesktopFamily.MacOS
        ? Cpu == Architecture.Arm64
        : (Linux || Windows) && Cpu == Architecture.X64;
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
    }
}
