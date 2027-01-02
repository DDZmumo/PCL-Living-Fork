// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.Windows;

internal sealed class WindowsJavaDiscovery : IJavaDiscoverySource
{
    public Task<IReadOnlyList<string>> Homes(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(PCLCS.Platform.WindowsJavaHomes.Read(token));
    }

    public IEnumerable<string> Executables(CancellationToken token)
    {
        foreach (var root in WindowsJavaRoots())
        {
            token.ThrowIfCancellationRequested();
            foreach (var dir in JavaDirectories.ChildDirectories(root))
            {
                token.ThrowIfCancellationRequested();
                yield return Path.Combine(dir, "bin", "java.exe");
            }
        }
        foreach (var root in WindowsLauncherRoots())
        {
            token.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) continue;
            foreach (var java in LauncherInstallations(root, token)) yield return java;
        }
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
        foreach (string dir in JavaDirectories.ChildDirectories(root))
        {
            token.ThrowIfCancellationRequested();
            foreach (var java in LauncherInstallations(dir, token, depth - 1)) yield return java;
        }
    }
}
