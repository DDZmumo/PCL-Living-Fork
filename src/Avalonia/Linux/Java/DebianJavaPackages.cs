// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Text.RegularExpressions;
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.Linux;

internal sealed class DebianJavaPackages : IJavaPackageSource
{
    public bool Manages(string path, string vendor) =>
        path.StartsWith("/usr/lib/jvm/", StringComparison.Ordinal) && vendor.Contains("Debian") &&
        File.Exists("/usr/bin/apt-cache");

    public async Task<string?> Candidate(int major, CancellationToken ct)
    {
        using var tool = Process.Start(new ProcessStartInfo("/usr/bin/apt-cache")
        {
            ArgumentList = { "policy", $"openjdk-{major}-jre-headless" },
            UseShellExecute = false, RedirectStandardOutput = true, Environment = { ["LC_ALL"] = "C" }
        }) ?? throw new IOException("无法查询本地软件包。");
        try
        {
            var result = await tool.StandardOutput.ReadToEndAsync(ct);
            await tool.WaitForExitAsync(ct);
            var version = Regex.Match(result, @"(?m)^\s*Candidate:\s*(\S+)").Groups[1].Value;
            return tool.ExitCode == 0 ? version : null;
        }
        catch (OperationCanceledException) { if (!tool.HasExited) tool.Kill(); throw; }
    }
}
