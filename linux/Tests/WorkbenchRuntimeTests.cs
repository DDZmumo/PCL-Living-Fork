// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class WorkbenchRuntimeTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "pcllf-test-profile");
    private static readonly string Manual = Path.Combine(Root, "便携 JDK", "bin", DesktopTarget.Current.JavaFile);
    private static readonly string SystemJava = Path.Combine(Root, "system", "bin", DesktopTarget.Current.JavaFile);

    private sealed class Discovery(JavaRuntime? manual = null) : IJavaDiscoveryService
    {
        public List<string> Probes { get; } = [];
        public Task<IReadOnlyList<JavaRuntime>> DiscoverAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<JavaRuntime>>([new(SystemJava, 21, DesktopTarget.Current.JavaArch)]);
        public Task<JavaRuntime> ProbeAsync(string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Probes.Add(path);
            return Task.FromResult(manual ?? throw new FileNotFoundException());
        }
    }

    [Theory]
    [InlineData(21, true, true)]
    [InlineData(17, true, false)]
    [InlineData(21, false, false)]
    [InlineData(0, true, false)]
    public async Task RestoredJavaMustBeRecheckedAndCompatible(int major, bool matchingArch, bool preferManual)
    {
        var discovery = new Discovery(major == 0 ? null :
            new JavaRuntime(Manual, major, matchingArch ? DesktopTarget.Current.JavaArch : "x86"));
        var runtime = new DesktopRuntime(new(Root, Manual, true),
            new WorkspaceData { JavaPriority = [Manual, SystemJava] }, discovery: discovery);
        var candidates = await runtime.DiscoverJavaAsync(default);
        Assert.Equal(Manual, Assert.Single(discovery.Probes));
        var selected = JavaDiscovery.SelectCompatible(candidates, Manual, 21);
        Assert.Equal(preferManual ? Manual : SystemJava, selected?.Path);
        Assert.Null(JavaDiscovery.SelectCompatible(candidates, Manual, 25));
    }

    [Fact]
    public async Task ImportPrioritySurvivesSwitchingJavaMajorAndRestarting()
    {
        var discovery = new Discovery(new(Manual, 17, DesktopTarget.Current.JavaArch));
        var runtime = new DesktopRuntime(new(Root, SystemJava, true),
            new WorkspaceData { JavaPriority = [Manual, Manual, SystemJava] }, discovery: discovery);
        var candidates = await runtime.DiscoverJavaAsync(default);
        Assert.Equal(Manual, Assert.Single(discovery.Probes));
        Assert.Equal(2, candidates.Count);
        Assert.Equal(Manual, JavaDiscovery.SelectCompatible(candidates, SystemJava, 17)?.Path);
        Assert.Equal(SystemJava, JavaDiscovery.SelectCompatible(candidates, Manual, 21)?.Path);
    }

    private sealed class Catalog : IInstanceService
    {
        public bool Isolated { get; set; }
        public bool PreferNew { get; set; }
        public IReadOnlyList<Instance> Scan(string root, CancellationToken token) =>
            [new(root, "current", "1.21.1", null) { Isolated = Isolated, SelectedByCore = !PreferNew },
                new(root, "new", "1.21.1", null) { SelectedByCore = PreferNew }];
    }

    [Fact]
    public async Task BackgroundRefreshPreservesUnchangedEditableTargetButReplacesChangedMetadata()
    {
        var catalog = new Catalog();
        var runtime = new DesktopRuntime(new(Root, "", true), new(), catalog: catalog);
        Assert.True(await runtime.RefreshAsync(default));
        var editing = Assert.IsType<Instance>(runtime.Selected);
        catalog.PreferNew = true;
        Assert.True(await runtime.RefreshAsync(default, "new", () => false));
        Assert.Same(editing, runtime.Selected);
        Assert.Same(editing, runtime.Versions[0]);
        Assert.Single(runtime.Versions, row => row.SelectedByCore);
        Assert.True(runtime.Select(editing));
        catalog.Isolated = true;
        Assert.True(await runtime.RefreshAsync(default, "new", () => false));
        Assert.NotSame(editing, runtime.Selected);
        Assert.Same(runtime.Versions[0], runtime.Selected);
        Assert.False(runtime.Select(editing));
    }

    [Fact]
    public async Task AbandonedFirstInstallDoesNotImplicitlyPickTheNewDefault()
    {
        var runtime = new DesktopRuntime(new(Root, "", true), new(), catalog: new Catalog { PreferNew = true });
        Assert.True(await runtime.RefreshAsync(default, "new", () => false));
        Assert.Null(runtime.Selected);
        Assert.False(runtime.Data.Selections.ContainsKey(runtime.Root));
        Assert.True(runtime.Select(runtime.Versions[0]));
        Assert.Equal("current", runtime.Selected?.Id);
    }
}
