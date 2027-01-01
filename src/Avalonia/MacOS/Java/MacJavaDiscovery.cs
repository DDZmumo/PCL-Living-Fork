// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.MacOS;

internal sealed class MacJavaDiscovery : IJavaDiscoverySource
{
    public IEnumerable<string> Executables(CancellationToken token)
    {
        string[] roots = ["/Library/Java/JavaVirtualMachines",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library/Java/JavaVirtualMachines")];
        foreach (var root in roots)
        {
            token.ThrowIfCancellationRequested();
            foreach (var folder in JavaDirectories.ChildDirectories(root))
            {
                token.ThrowIfCancellationRequested();
                yield return Path.Combine(folder, "Contents", "Home", "bin", "java");
            }
        }
    }

    public async Task<IReadOnlyList<string>> Homes(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        const string javaHome = "/usr/libexec/java_home";
        if (!File.Exists(javaHome)) return [];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var process = Process.Start(new ProcessStartInfo(javaHome) {
                ArgumentList = { "-F" }, UseShellExecute = false,
                RedirectStandardError = true, RedirectStandardOutput = true
            });
            if (process == null) return [];
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var error = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                var home = (await output).Trim();
                await error;
                return process.ExitCode == 0 && Directory.Exists(home) ? [home] : [];
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill();
                token.ThrowIfCancellationRequested();
                return [];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return [];
        }
    }
}
