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
    private static readonly StringComparer Paths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static JavaRuntime? SelectCompatible(IReadOnlyList<JavaRuntime> candidates, string? preferred, int major) =>
        candidates.FirstOrDefault(j => Paths.Equals(j.Path, preferred) && j.Supports(major))
        ?? candidates.FirstOrDefault(j => j.Supports(major));

    // A portable JDK imported by the user need not appear in PATH, JAVA_HOME or the registry.
    // Persist paths only. Re-probe missing candidates before treating them as usable runtimes.
    internal static async Task<IReadOnlyList<JavaRuntime>> DiscoverConfiguredAsync(IJavaDiscoveryService service,
        string preferred, IReadOnlyList<string> priority, CancellationToken token)
    {
        var found = (await service.DiscoverAsync(token).ConfigureAwait(false)).ToList();
        var seen = found.Select(j => j.Path).ToHashSet(Paths);
        var ranks = new Dictionary<string, int>(Paths);
        foreach (var path in priority)
            if (!string.IsNullOrWhiteSpace(path)) ranks.TryAdd(path, ranks.Count);

        foreach (var path in ranks.Keys.Prepend(preferred))
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
                (OperatingSystem.IsWindows() && (path.StartsWith(@"\\") || path.StartsWith("//"))) ||
                !Paths.Equals(Path.GetFileName(path), DesktopTarget.Current.JavaFile) || !seen.Add(path)) continue;
            try
            {
                var runtime = await service.ProbeAsync(path, token).ConfigureAwait(false);
                if (Paths.Equals(runtime.Path, path) || seen.Add(runtime.Path)) found.Add(runtime);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
                InvalidDataException or NotSupportedException or System.ComponentModel.Win32Exception)
            {
                // A disconnected drive or invalid installation must not hide the other candidates.
                System.Diagnostics.Debug.WriteLine(e.Message);
            }
        }
        token.ThrowIfCancellationRequested();
        return found.OrderBy(j => ranks.GetValueOrDefault(j.Path, int.MaxValue)).ToArray();
    }

    public async Task<IReadOnlyList<JavaRuntime>> DiscoverAsync(CancellationToken token)
    {
        var result = new List<JavaRuntime>();
        var target = DesktopTarget.Current;
        var seen = new HashSet<string>(Paths);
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
