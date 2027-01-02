// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class JavaDiscoveryTests
{
    private sealed class RegisteredJdks(string home) : IJavaDiscoverySource
    {
        public Task<IReadOnlyList<string>> Homes(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<string>>([home]);
        public IEnumerable<string> Executables(CancellationToken token) => [];
    }

    [Fact]
    public async Task RegistryProvidersAreIsolatedAndObserveCancellation()
    {
        var first = new RegisteredJdks("one");
        var second = new RegisteredJdks("two");
        Assert.Equal("one", Assert.Single(await RegisteredJava.Homes(default, first)));
        Assert.Equal("two", Assert.Single(await RegisteredJava.Homes(default, second)));
        Assert.Empty(await RegisteredJava.Homes(default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RegisteredJava.Homes(new(true), first));
    }

    private static readonly string Root = Path.GetFullPath("test Java 运行时");
    private static string FileFor(string name) => Path.Combine(Root, name, "bin", DesktopTarget.Current.JavaFile);
    private static JavaRuntime Runtime(string name, int major = 21) => new(FileFor(name), major, DesktopTarget.Current.JavaArch);

    private sealed class Catalog(params JavaRuntime[] installed) : IJavaDiscoveryService
    {
        public List<string> Probes { get; } = [];
        public Task<IReadOnlyList<JavaRuntime>> DiscoverAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<JavaRuntime>>(installed);

        public Task<JavaRuntime> ProbeAsync(string path, CancellationToken token)
        {
            Probes.Add(path);
            if (path == FileFor("timeout")) throw new TimeoutException();
            if (path == FileFor("invalid")) return Task.FromResult(Runtime("invalid", 0));
            return Task.FromResult(Runtime("confirmed"));
        }
    }

    [Fact]
    public async Task ImportedPathsOnlyRankKnownRuntimesWithoutExecutingSuggestions()
    {
        var first = Runtime("system");
        var second = Runtime("other");
        var service = new Catalog(first, second, first, Runtime("bad", 0));
        var data = new WorkspaceData { JavaSuggestions = [
            Path.Combine(Root, "other", "bin") + Path.DirectorySeparatorChar,
            FileFor("untrusted"), Path.Combine(Root, "untrusted"), "relative", "", "not\0valid"] };
        var desktop = new DesktopRuntime(new(Root, "", false), data, discovery: service);
        var result = await desktop.DiscoverJavaAsync(default);
        Assert.Equal(new[] { second, first }, result);
        Assert.Empty(service.Probes);
        Assert.Empty(data.JavaPriority);
        Assert.Equal(FileFor("untrusted"), Assert.Single(JavaDiscovery.UnconfirmedPaths(data.JavaSuggestions, result)));
        data.JavaPriority.Add(first.Path);
        Assert.Equal(first, (await desktop.DiscoverJavaAsync(default))[0]);
        Assert.Empty(service.Probes);
    }

    [Fact]
    public async Task BrokenOrRepeatedLocalEntriesCannotHideOtherCandidates()
    {
        var service = new Catalog(Runtime("system"));
        var alias = FileFor("alias");
        var candidates = await JavaDiscovery.DiscoverConfiguredAsync(service, alias,
            [alias, FileFor("timeout"), FileFor("invalid"), FileFor("confirmed"), "relative", Path.Combine(Root, "not-an-executable")],
            default);
        Assert.Equal(new[] { alias, FileFor("timeout"), FileFor("invalid") }, service.Probes);
        Assert.Equal(new[] { Runtime("confirmed"), Runtime("system") }, candidates);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            JavaDiscovery.DiscoverConfiguredAsync(service, alias, [], canceled.Token));
    }

    [Fact]
    public void ImportsNormalizeHomeBinAndExecutableButNotNetworkOrRelativePaths()
    {
        var home = Path.Combine(Root, "JDK 21");
        var bin = Path.Combine(home, "bin");
        var executable = FileFor("JDK 21");
        Assert.Equal(executable, JavaDiscovery.NormalizeExecutable($"\"{home}\""));
        Assert.Equal(executable, JavaDiscovery.NormalizeExecutable(bin + Path.DirectorySeparatorChar));
        Assert.Equal(executable, JavaDiscovery.NormalizeExecutable(executable));
        Assert.Throws<IOException>(() => JavaDiscovery.NormalizeExecutable("bin/java"));
        Assert.Throws<IOException>(() => JavaDiscovery.NormalizeExecutable("bad\0path"));
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(executable, JavaDiscovery.NormalizeExecutable(Path.Combine(bin, "JAVAW.EXE")));
        Assert.Throws<IOException>(() => JavaDiscovery.NormalizeExecutable(Path.Combine(bin, "not-java.exe")));
        Assert.Empty(JavaDiscovery.UnconfirmedPaths([@"\\server\share\bin\java.exe", @"\\?\C:\jdk\bin\java.exe",
            "//server/share/bin/java.exe", @"C:\test:stream\java.exe"], []));
    }

    [Fact]
    public void RegisteredHomesAcceptBinWithoutAddingAnotherBin()
    {
        var target = DesktopTarget.Current;
        var bin = Path.Combine(Root, "jdk", "bin");
        var first = target.JavaCandidates([$" \"{bin}\" "]).Take(3);
        Assert.Contains(FileFor("jdk"), first);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => target.JavaCandidates([], canceled.Token).ToArray());
    }

    [Fact]
    public void OracleForwarderIsNotASecondInstallationButRealDistributionsRemainDistinct()
    {
        var installed = Runtime("jdk") with { ProbedVersion = new Version(21, 0, 3, 0) };
        var second = installed with { Path = FileFor("other") };
        var shim = installed with { Path = "C:/Program Files/Common Files/Oracle/Java/javapath_target_123/java.exe" };
        Assert.Equal(new[] { installed, second }, JavaDiscovery.PreferInstallations([shim, installed, second, installed]));
        Assert.Equal(shim, Assert.Single(JavaDiscovery.PreferInstallations([shim])));
        Assert.Equal(2, JavaDiscovery.PreferInstallations([shim with { Arch = "x86" }, installed]).Count);
    }

    [Fact]
    public async Task StalePriorityCannotBringBackAnOracleForwarder()
    {
        var installed = Runtime("jdk") with { ProbedVersion = new Version(21, 0, 3, 0) };
        var shim = installed with { Path = Path.Combine(Root, "Common Files", "Oracle", "Java", "javapath", DesktopTarget.Current.JavaFile) };
        var result = await JavaDiscovery.DiscoverConfiguredAsync(new Catalog(shim, installed), shim.Path, [shim.Path], default);
        Assert.Equal(installed, Assert.Single(result));
    }

    [Fact]
    public void InvalidOrStaleReleaseCannotOverrideTheProbe()
    {
        var runtime = JavaDiscovery.FromInstallation(new(FileFor("jdk"), new Version(17, 0, 5, 0), "X64", "HotSpot"),
            ["JAVA_RUNTIME_VERSION=\"17.broken\"", "JAVA_VERSION=\"99\""]);
        Assert.Equal("17.0.5.0", runtime.Version);
        Assert.Equal("x64", runtime.Arch);
        Assert.Throws<InvalidDataException>(() => JavaDiscovery.FromInstallation(
            new(FileFor("bad"), new Version(0, 0), "x64", null), []));
        Assert.False(Runtime("bad", 0).Supports(0));
    }

    [Theory]
    [InlineData("1.8.0_491-b10", "8.0.491.0")]
    [InlineData("21", "21.0.0.0")]
    [InlineData("17.0.21.0.3+1-LTS-2", "17.0.21.0")]
    [InlineData("17.0.broken", null)]
    [InlineData("21.0.1oops", null)]
    public void ComparableVersionsUseJavaMajors(string input, string? expected) =>
        Assert.Equal(expected, JavaUpdates.ComparisonVersion(input)?.ToString());
}
