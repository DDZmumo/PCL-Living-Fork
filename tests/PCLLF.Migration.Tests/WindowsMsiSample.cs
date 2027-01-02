// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using PCLCS;
using PCLCS.Applications;
using PCLCS.Network;

// Opt-in Windows runner only. Pin the release, exercise the exact production
// save/verify path, then unpack an administrative image without registering a
// system Java, requesting UAC, or changing desktop preferences.
internal static class WindowsMsiSample
{
    internal static async Task<int> Run()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException();
        const string name = "OpenJDK8U-jre_x64_windows_hotspot_8u514b01.msi";
        const string source = "https://github.com/adoptium/temurin8-binaries/releases/download/jdk8u514-b01/";
        var package = new JavaRuntimePackage("08", "temurin", "8.0.514+1", 8, "x64", "jre", name, 32038912);
        var archive = new JavaRuntimeArchive(new Uri(source + name),
            "595e113a6e208b032c092c23c5527fc811ba9cf7e7d5fe61184ec7a163a305bc");
        using var http = new HttpClient(new SafeRedirectHandler(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false
        }));
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PCL-Living-Fork/1.0");
        var store = new JavaWindowsInstaller(http);
        var root = Directory.CreateTempSubdirectory("java-msi-");
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var token = deadline.Token;
            var saved = await store.SaveCoreAsync(package, archive, root.FullName, false, action => action(), _ => { },
                token, WindowsInstallerTrust.Verify, _ => throw new IOException("Save-only unexpectedly elevated."));
            if (saved.Installed || saved.RestartRequired || !File.Exists(saved.Path))
                throw new IOException("Expected a standalone verified download.");
            using (var held = new FileStream(saved.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
                await ManagedJavaArchive.VerifyAsync(held, package, archive, null, token);
            WindowsInstallerTrust.Verify(saved.Path, "temurin");
            try
            {
                WindowsInstallerTrust.Verify(saved.Path, "microsoft");
                throw new IOException("A different publisher was accepted.");
            }
            catch (InvalidDataException) { }
            Console.WriteLine("PASS official Temurin MSI save-only, digest, Authenticode and wrong publisher rejection");

            // msiexec runs the administrative sequence in the system service.
            // It must be able to reopen the database and use its own code page.
            string image = root.CreateSubdirectory("image").FullName;
            string log = Path.Combine(root.FullName, "installer.log");
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"))
            {
                UseShellExecute = false, WorkingDirectory = root.FullName,
                ArgumentList = { "/a", saved.Path, "/qn", "/norestart", "/L*V!", log, "TARGETDIR=" + image }
            };
            using var installer = Process.Start(start) ?? throw new IOException("Windows Installer did not start.");
            try { await installer.WaitForExitAsync(token); }
            finally
            {
                if (!installer.HasExited)
                {
                    installer.Kill(entireProcessTree: true);
                    installer.WaitForExit(5000);
                }
                if (File.Exists(log))
                {
                    // Log only standard action identifiers, never the command line or MSI properties.
                    var actions = File.ReadLines(log).Select(line =>
                        System.Text.RegularExpressions.Regex.Match(line, @"^Action start [\d:]+: ([A-Za-z0-9_]+)\."))
                        .Where(m => m.Success).Select(m => m.Groups[1].Value).TakeLast(5);
                    Console.WriteLine("Windows Installer actions " + string.Join(", ", actions));
                }
            }
            if (installer.ExitCode != 0) throw new IOException($"Windows Installer /a exit {installer.ExitCode}.");
            var candidate = Directory.EnumerateFiles(image, "java.exe", SearchOption.AllDirectories).Single();
            var java = (await JavaCatalog.ReadAsync([candidate], token)).Single();
            if (java.Version.Major != 8 || java.Architecture?.ToLowerInvariant() is not ("x86_64" or "amd64" or "x64"))
                throw new IOException("The MSI did not supply the requested x64 Java 8.");
            Console.WriteLine($"PASS Windows Installer administrative image, real Java {java.Version} {java.Architecture}");
            return 0;
        }
        finally { root.Delete(true); }
    }
}
