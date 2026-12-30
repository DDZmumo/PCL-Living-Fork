// SPDX-License-Identifier: MPL-2.0
using PCLCS.Applications;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

public sealed record JavaRuntime(string Path, int Major, string Arch)
{
    internal Version? ProbedVersion { get; init; }
    public string Vendor { get; init; } = "";
    public string Version { get; init; } = "";
    public string Machine { get; init; } = "";
    public bool Compatible => Supports(17);
    public bool Supports(int major, DesktopTarget? target = null) =>
        Major == major && (target ?? DesktopTarget.Current).MatchesArchitecture(Arch);
    public override string ToString() => $"Java {Major} · {Arch}   {Path}";
}

public interface IJavaDiscoveryService
{
    Task<IReadOnlyList<JavaRuntime>> DiscoverAsync(CancellationToken token);
    Task<JavaRuntime> ProbeAsync(string path, CancellationToken token);
}

public sealed class JavaDiscovery : IJavaDiscoveryService
{
    public async Task<IReadOnlyList<JavaRuntime>> DiscoverAsync(CancellationToken token)
    {
        var result = new List<JavaRuntime>();
        var target = DesktopTarget.Current;
        var seen = new HashSet<string>(target.Windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var registered = await RegisteredJava.Homes(token);
        foreach (var path in target.JavaCandidates(registered).Where(File.Exists))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                // Debian also exposes aliases of the JDK directory itself.
                var real = File.ResolveLinkTarget(path, true)?.FullName ?? path;
                var home = Directory.GetParent(real)?.Parent;
                if (home?.ResolveLinkTarget(true) is DirectoryInfo resolved)
                    real = Path.Combine(resolved.FullName, "bin", target.JavaFile);
                if (!seen.Add(real)) continue;
                var java = await ProbeAsync(real, token);
                if (!result.Contains(java)) result.Add(java);
            }
            catch (Exception e) when (e is not OperationCanceledException) { Console.Error.WriteLine(e.Message); }
        }
        return result.OrderByDescending(j => j.Compatible).ToArray();
    }

    public async Task<JavaRuntime> ProbeAsync(string path, CancellationToken token)
    {
        var target = DesktopTarget.Current;
        if (!Path.IsPathFullyQualified(path) || !Path.GetFileName(path).Equals(target.JavaFile,
            target.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) || !File.Exists(path))
            throw new FileNotFoundException($"请选择有效的 bin/{target.JavaFile} 可执行文件。");
        token.ThrowIfCancellationRequested();
        var java = (await JavaCatalog.ReadAsync([path], token).ConfigureAwait(false)).SingleOrDefault()
            ?? throw new IOException("Java 检测失败，请确认可执行权限、版本和架构。");
        return FromInstallation(java, ReleaseProperties(path));
    }

    // The shared catalog returns the verified major version, architecture and VM.
    // The JDK release file supplies optional display and update metadata only.
    private static string[] ReleaseProperties(string executable)
    {
        try
        {
            var real = File.ResolveLinkTarget(executable, true)?.FullName ?? executable;
            if (Directory.GetParent(real)?.Parent is not { } home) return [];
            var release = new FileInfo(Path.Combine(home.FullName, "release"));
            if (release is { Exists: true, Length: > 0 and <= 65536 } && release.LinkTarget == null)
                return File.ReadAllLines(release.FullName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return [];
    }

    public static JavaRuntime FromInstallation(JavaInstallation java, IReadOnlyList<string> properties)
    {
        if (string.IsNullOrWhiteSpace(java.Architecture)) throw new InvalidDataException("无法识别 Java 架构。");
        string? Property(string name) => properties.FirstOrDefault(line => line.StartsWith(name + "=", StringComparison.Ordinal))
            ?[(name.Length + 1)..].Trim().Trim('"');
        return new(java.Executable, java.Version.Major, java.Architecture.ToLowerInvariant())
        {
            Version = Property("JAVA_RUNTIME_VERSION") ?? Property("JAVA_VERSION") ?? java.Version.ToString(),
            Vendor = Property("IMPLEMENTOR") ?? "", Machine = java.VirtualMachine ?? "", ProbedVersion = java.Version
        };
    }
}
