// SPDX-License-Identifier: MPL-2.0
using PCLCS.Applications;
using JavaRuntimePackage = PCLCS.JavaRuntimePackage;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

public sealed record JavaRuntime(string Path, int Major, string Arch)
{
    internal Version? ProbedVersion { get; init; }
    public string Vendor { get; init; } = "";
    public string Version { get; init; } = "";
    public string Machine { get; init; } = "";
    public JavaRuntimePackage? ManagedPackage { get; init; }
    public bool Compatible => Supports(17);
    public bool Supports(int major, DesktopTarget? target = null) =>
        Major is > 4 and < 100 && Major == major && (target ?? DesktopTarget.Current).MatchesArchitecture(Arch);
    public override string ToString() => $"Java {Major} · {Arch}   {Path}";
}

public interface IJavaDiscoveryService
{
    Task<IReadOnlyList<JavaRuntime>> DiscoverAsync(CancellationToken token);
    Task<JavaRuntime> ProbeAsync(string path, CancellationToken token);
}

public sealed class JavaDiscovery(IJavaDiscoverySource? source = null) : IJavaDiscoveryService
{
    private static readonly StringComparer Paths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    // Lexical only. A suggestion can come from another launcher, so even opening
    // the file or following a link must wait for an explicit import.
    private static string? Candidate(string? value, bool allowFolder)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl)) return null;
        string path = value.Trim().Trim('"');
        var target = DesktopTarget.Current;
        if (!Path.IsPathFullyQualified(path) || target.Windows &&
            (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path.AsSpan(2).Contains(':'))) return null;
        try
        {
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var name = Path.GetFileName(path);
            if (Paths.Equals(name, target.JavaFile)) return path;
            if (!allowFolder || string.IsNullOrWhiteSpace(name)) return null;
            if (target.Windows && Paths.Equals(name, "javaw.exe"))
                return Path.Combine(Path.GetDirectoryName(path)!, target.JavaFile);
            if (target.Windows && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            return Paths.Equals(name, "bin") ? Path.Combine(path, target.JavaFile) : Path.Combine(path, "bin", target.JavaFile);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return null; }
    }

    public static string NormalizeExecutable(string path) => Candidate(path, true)
        ?? throw new IOException($"请选择本机 Java 安装目录或 bin/{DesktopTarget.Current.JavaFile}。");

    public static IReadOnlyList<string> UnconfirmedPaths(IEnumerable<string>? suggestions, IReadOnlyList<JavaRuntime> trusted)
    {
        var seen = trusted.Select(java => java.Path).ToHashSet(Paths);
        var pending = new List<string>();
        foreach (var value in suggestions ?? [])
            if (Candidate(value, true) is { } path && seen.Add(path)) pending.Add(path);
        return pending;
    }

    public static JavaRuntime? SelectCompatible(IReadOnlyList<JavaRuntime> candidates, string? preferred, int major) =>
        candidates.FirstOrDefault(j => Paths.Equals(j.Path, preferred) && j.Supports(major))
        ?? candidates.FirstOrDefault(j => j.Supports(major));

    public static JavaRuntime? SelectForGame(IReadOnlyList<JavaRuntime> candidates, string? preferred, Instance game) =>
        candidates.FirstOrDefault(j => Paths.Equals(j.Path, preferred) && game.Accepts(j))
        ?? candidates.FirstOrDefault(j => game.Accepts(j));

    // A portable JDK imported by the user need not appear in PATH, JAVA_HOME or the registry.
    // Persist paths only. Re-probe missing candidates before treating them as usable runtimes.
    internal static async Task<IReadOnlyList<JavaRuntime>> DiscoverConfiguredAsync(IJavaDiscoveryService service,
        string preferred, IReadOnlyList<string> priority, CancellationToken token, IReadOnlyList<string>? suggestions = null)
    {
        token.ThrowIfCancellationRequested();
        static bool Valid(JavaRuntime java) => java.Major is > 4 and < 100 &&
            !string.IsNullOrWhiteSpace(java.Path) && !string.IsNullOrWhiteSpace(java.Arch);
        var found = (await service.DiscoverAsync(token).ConfigureAwait(false))
            .Where(Valid).DistinctBy(j => j.Path, Paths).ToList();
        var seen = found.Select(j => j.Path).ToHashSet(Paths);
        var attempted = new HashSet<string>(Paths);
        var ranks = new Dictionary<string, int>(Paths);
        foreach (var value in priority)
            if (Candidate(value, false) is { } path) ranks.TryAdd(path, ranks.Count);

        foreach (var requested in ranks.Keys.Prepend(preferred).ToArray())
        {
            token.ThrowIfCancellationRequested();
            if (Candidate(requested, false) is not { } path || seen.Contains(path) || !attempted.Add(path)) continue;
            try
            {
                var runtime = await service.ProbeAsync(path, token).ConfigureAwait(false);
                if (!Valid(runtime)) continue;
                if (ranks.TryGetValue(path, out int rank))
                    ranks[runtime.Path] = Math.Min(rank, ranks.GetValueOrDefault(runtime.Path, int.MaxValue));
                if (seen.Add(runtime.Path)) found.Add(runtime);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
                InvalidDataException or NotSupportedException or TimeoutException or System.ComponentModel.Win32Exception)
            {
                // A disconnected drive or invalid installation must not hide the other candidates.
                System.Diagnostics.Debug.WriteLine(e.Message);
            }
        }
        token.ThrowIfCancellationRequested();
        // Rank already verified installations only. Imported paths are never
        // appended to the probe queue or promoted to a launch selection here.
        foreach (var path in UnconfirmedPaths(suggestions, []))
            if (seen.Contains(path)) ranks.TryAdd(path, ranks.Count);
        return PreferInstallations(found).OrderBy(j => ranks.GetValueOrDefault(j.Path, int.MaxValue)).ToArray();
    }

    public async Task<IReadOnlyList<JavaRuntime>> DiscoverAsync(CancellationToken token)
    {
        var target = DesktopTarget.Current;
        var seen = new HashSet<string>(Paths);
        var registered = await RegisteredJava.Homes(token, source).ConfigureAwait(false);
        var candidates = new List<string>();
        var local = target.Windows ? JavaSettingsDownloads.ManagedExecutables(token) : [];
        foreach (var path in target.JavaCandidates(registered, token)
            .Concat(source?.Executables(token) ?? []).Concat(local).Distinct(Paths))
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(path)) continue;
            try
            {
                var real = ResolveAliases(path);
                if (seen.Add(real)) candidates.Add(real);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { System.Diagnostics.Debug.WriteLine(e.Message); }
        }
        // Keep priority stable across slow or broken installations. Finishing a
        // probe first does not make it a better candidate for the next launch.
        var result = new JavaRuntime?[candidates.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, candidates.Count),
            new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 4 }, async (index, ct) =>
        {
            try { result[index] = await ProbeAsync(candidates[index], ct).ConfigureAwait(false); }
            catch (Exception e) when (e is not OperationCanceledException) { System.Diagnostics.Debug.WriteLine(e.Message); }
        }).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return PreferInstallations(result.OfType<JavaRuntime>());
    }

    // A link may be the executable, the bin directory, or the entire JDK.
    // Only resolve paths from system discovery and explicit local imports.
    private static string ResolveAliases(string path)
    {
        var real = File.ResolveLinkTarget(path, true)?.FullName ?? path;
        if (Directory.GetParent(real) is { } bin)
        {
            bin = bin.ResolveLinkTarget(true) as DirectoryInfo ?? bin;
            real = Path.Combine(bin.FullName, Path.GetFileName(real));
            if (bin.Parent?.ResolveLinkTarget(true) is DirectoryInfo home)
                real = Path.Combine(home.FullName, bin.Name, Path.GetFileName(real));
        }
        return Candidate(real, false) ?? throw new IOException("Java 的目标路径无效。");
    }

    internal static IReadOnlyList<JavaRuntime> PreferInstallations(IEnumerable<JavaRuntime> candidates)
    {
        // Oracle's javapath is a forwarding executable, not a link to bin/java.exe.
        // Retain it when no corresponding verified installation is available.
        static bool Shim(JavaRuntime java) => java.Path.Replace('\\', '/')
            .Contains("/Common Files/Oracle/Java/javapath", StringComparison.OrdinalIgnoreCase);
        var distinct = candidates.DistinctBy(j => j.Path, Paths).ToArray();
        var installed = distinct.Where(j => !Shim(j)).Select(j => (j.ProbedVersion, j.Arch)).ToHashSet();
        return distinct.Where(j => !Shim(j) || j.ProbedVersion == null || !installed.Contains((j.ProbedVersion, j.Arch)))
            .OrderByDescending(j => j.Compatible).ThenBy(Shim).ToArray();
    }

    public async Task<JavaRuntime> ProbeAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        path = NormalizeExecutable(path);
        if (!File.Exists(path))
            throw new FileNotFoundException($"请选择有效的 bin/{DesktopTarget.Current.JavaFile} 可执行文件。");
        path = ResolveAliases(path);
        var java = (await JavaCatalog.ReadAsync([path], token).ConfigureAwait(false)).SingleOrDefault()
            ?? throw new IOException("Java 检测失败，请确认可执行权限、版本和架构。");
        token.ThrowIfCancellationRequested();
        var runtime = FromInstallation(java, ReleaseProperties(path));
        if (OperatingSystem.IsWindows() && JavaSettingsDownloads.InStore(path))
            runtime = runtime with { ManagedPackage = JavaSettingsDownloads.PackageFor(path) };
        // Oracle 8 commonly ships a release file without IMPLEMENTOR. Read the
        // executable's version resource only after that exact JVM was verified.
        if (OperatingSystem.IsWindows() && string.IsNullOrWhiteSpace(runtime.Vendor))
        {
            try
            {
                if (System.Diagnostics.FileVersionInfo.GetVersionInfo(path).CompanyName is { Length: > 0 } vendor)
                    runtime = runtime with { Vendor = vendor };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            { System.Diagnostics.Debug.WriteLine(e.Message); }
        }
        return runtime;
    }

    // The shared catalog returns the verified major version, architecture and VM.
    // The JDK release file supplies optional display and update metadata only.
    private static string[] ReleaseProperties(string executable)
    {
        try
        {
            if (Directory.GetParent(executable)?.Parent is not { } home) return [];
            var release = new FileInfo(Path.Combine(home.FullName, "release"));
            if (release is { Exists: true, Length: > 0 and <= 65536 } && release.LinkTarget == null)
                return File.ReadAllLines(release.FullName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return [];
    }

    public static JavaRuntime FromInstallation(JavaInstallation java, IReadOnlyList<string> properties)
    {
        if (java.Version.Major is <= 4 or >= 100) throw new InvalidDataException("无法识别 Java 版本。");
        if (string.IsNullOrWhiteSpace(java.Architecture)) throw new InvalidDataException("无法识别 Java 架构。");
        string? Property(string name) => properties.FirstOrDefault(line => line.StartsWith(name + "=", StringComparison.Ordinal))
            ?[(name.Length + 1)..].Trim().Trim('"');
        string? DisplayVersion(string key)
        {
            var raw = Property(key);
            return raw != null && JavaUpdates.ComparisonVersion(raw)?.Major == java.Version.Major ? raw : null;
        }
        return new(java.Executable, java.Version.Major, java.Architecture.Trim().ToLowerInvariant())
        {
            Version = DisplayVersion("JAVA_RUNTIME_VERSION") ?? DisplayVersion("JAVA_VERSION") ?? java.Version.ToString(),
            Vendor = Property("IMPLEMENTOR") ?? Property("JAVA_VENDOR") ?? "",
            Machine = java.VirtualMachine ?? "", ProbedVersion = java.Version
        };
    }
}
