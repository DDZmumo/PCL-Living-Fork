using System.Diagnostics;
using PCLLF.Desktop.Platform;
using System.Text.RegularExpressions;

namespace PCLLF.Desktop.Backend;

public sealed record JavaRuntime(string Path, int Major, string Arch)
{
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
        var start = new ProcessStartInfo(path) {
            CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false,
            ArgumentList = { "-XshowSettings:properties", "-version" }
        };
        using var process = Process.Start(start) ?? throw new IOException("无法运行 Java。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            var output = await stderr + "\n" + await stdout;
            if (process.ExitCode != 0) throw new IOException("Java 检测失败，请确认可执行权限和架构。");
            return Parse(path, output);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(true);
            token.ThrowIfCancellationRequested();
            throw new TimeoutException("Java 检测超时。");
        }
    }

    public static JavaRuntime Parse(string path, string output)
    {
        string Property(string name) => Regex.Match(output,
            @"(?m)^\s*" + Regex.Escape(name) + @"\s*=\s*([^\r\n]+)").Groups[1].Value.Trim();
        var version = Property("java.version");
        var match = Regex.Match(version, @"^(?:1\.)?(\d+)");
        var arch = Property("os.arch");
        if (!int.TryParse(match.Groups[1].Value, out var major) || arch.Length == 0)
            throw new InvalidDataException("无法识别 Java 版本或架构。");
        return new(path, major, arch)
        {
            Version = version, Vendor = Property("java.vendor"), Machine = Property("java.vm.name")
        };
    }
}
