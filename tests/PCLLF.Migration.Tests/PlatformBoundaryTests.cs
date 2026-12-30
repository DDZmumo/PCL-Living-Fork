// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLCS.Applications;
using PCLCS.Platform;
using PCLCS.Agent;
using PCLCS.Startup;

internal static class PlatformBoundaryTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("platform composition keeps desktop assemblies out of Core and WPF out of Windows services", Dependencies);
        yield return ("unavailable Windows services fail explicitly while ordinary launches still reserve", Unavailable);
        yield return ("registry storage kinds retain physical Windows type codes", Storage);
        yield return ("Windows discovery filters PATH and Java homes and honors cancellation", JavaLocations);
        yield return ("desktop Java migration preserves the preference for complete installations", JavaPriority);
        foreach (var test in LauncherUpdateTests.Cases()) yield return test;
    }

    private static void Dependencies() {
        var windows = typeof(WindowsLauncherPlatform).Assembly;
        var core = typeof(LauncherSession).Assembly;
        if (core == windows || core.GetReferencedAssemblies().Any(name => name.Name == windows.GetName().Name))
            throw new Exception("Core imports platform implementation");
        foreach (var assembly in new[] { windows, core }) {
            if (assembly.GetReferencedAssemblies().Any(n => n.Name is "PresentationFramework" or "PresentationCore" or "WindowsBase"
                or "System.Windows.Forms" or "LivingPCL" || n.Name!.Contains("WPF", StringComparison.OrdinalIgnoreCase)))
                throw new Exception("Platform layer depends on UI");
        }
        foreach (var type in new[] { typeof(WindowsJavaLocations), typeof(WindowsJavaInstallerPlatform),
            typeof(WindowsInstallerTrust), typeof(WindowsChildProcessJobObject), typeof(WindowsSystemServices),
            typeof(WindowsUpdateInstaller), typeof(LegacySettingsRegistryStore), typeof(BackupStorageRegistryStore),
            typeof(LauncherWindowActivation), typeof(LegacyWindowDragNative), typeof(PCL.NativeMemoryOptimizer) }) {
            if (type.Assembly != windows || core.GetType(type.FullName!) is not null)
                throw new Exception("Misplaced Windows implementation " + type.FullName);
        }
        if (typeof(ILegacySettingsStore).GetMethod("GetValueKind")!.ReturnType != typeof(SettingValueKind))
            throw new Exception("Neutral store exposes a Windows type");
    }
    private static void Storage() {
        foreach (var value in Enum.GetValues<SettingValueKind>())
            if ((int)value != (int)Enum.Parse(typeof(Microsoft.Win32.RegistryValueKind), value.ToString()))
                throw new Exception("Registry value kind changed");
    }
    private static void Unavailable() {
        var session = new LauncherSession();
        if (session.Platform.MemoryOptimizationAvailable || session.Platform.Credentials != null ||
            session.Platform.JavaDiscovery is not null || session.Platform.RegisteredJavaHomes(default).Any()) throw new Exception("Unavailable services advertised");
        try { session.Platform.OptimizeMemory(); throw new Exception("Falsely claimed optimization"); }
        catch (PlatformNotSupportedException) { }
        try { JavaUtils.RefreshListAsync(discovery: session.Platform.JavaDiscovery).GetAwaiter().GetResult(); throw new Exception("Missing Java provider accepted"); }
        catch (PlatformNotSupportedException) { }
        var temp = Directory.CreateTempSubdirectory();
        try {
            var launch = session.TryBeginLaunch(new(temp.FullName, temp.FullName))!;
            launch.EndLaunch();
            if (!launch.Settled.IsCompleted) throw new Exception("Failed to settle");
        } finally { temp.Delete(true); }
    }
    private static void JavaLocations() {
        var temp = Directory.CreateTempSubdirectory("pcl-java-locations-");
        try {
            string Create(string folder) {
                var path = Directory.CreateDirectory(Path.Combine(temp.FullName, folder, "bin")).FullName;
                File.WriteAllText(Path.Combine(path, "java.exe"), "Not executable");
                return path;
            }
            string direct = Create("PATH with spaces"), home = Create("home"), windowsApps = Create("WindowsApps");
            string path = string.Join(Path.PathSeparator, "relative", '"' + direct + '"', windowsApps);
            string?[] homes = [null, "", Path.GetDirectoryName(home), direct, windowsApps, @"\\server\share"];
            var found = WindowsJavaLocations.DirectFolders(path, homes).ToArray();
            if (!found.SequenceEqual([direct, home, direct]))
                throw new Exception("Untrusted or missing Java location: " + string.Join(", ", found.Select(item => Path.GetRelativePath(temp.FullName, item))));
            using var stop = new CancellationTokenSource();
            using var probe = WindowsJavaLocations.DirectFolders(path, homes, stop.Token).GetEnumerator();
            if (!probe.MoveNext() || probe.Current != direct) throw new Exception("First PATH location changed");
            stop.Cancel();
            try { probe.MoveNext(); throw new Exception("Continued after cancellation"); }
            catch (OperationCanceledException error) when (error.CancellationToken == stop.Token) { }
        } finally { temp.Delete(true); }
    }
    private sealed class Discovery(string preferred) : IJavaDiscovery {
        public IReadOnlyList<string> CandidateFolders(CancellationToken token) {
            token.ThrowIfCancellationRequested();
            return [preferred];
        }
        public IEnumerable<string> DirectFolders(CancellationToken token) => throw new Exception("Sorting triggered a global search");
    }
    private static void JavaPriority() {
        var temp = Directory.CreateTempSubdirectory("pcl-java-priority-");
        try {
            string preferred = Path.Combine(temp.FullName, "preferred");
            var ordinary = new Java(Path.Combine(temp.FullName, "other", "bin"), new Version(21, 0)) { available = true };
            var complete = new Java(Path.Combine(preferred, "bin"), new Version(17, 0)) { available = true };
            var sorted = JavaUtils.SortAsync([ordinary, complete], default, null, new Discovery(preferred)).GetAwaiter().GetResult();
            if (!ReferenceEquals(sorted[0], complete)) throw new Exception("Platform's preferred installation lost");
            sorted = JavaUtils.SortAsync([complete, ordinary], default, null).GetAwaiter().GetResult();
            if (!ReferenceEquals(sorted[0], ordinary)) throw new Exception("Session search locations leaked into portable sorting");
        } finally { temp.Delete(true); }
    }
}
