// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

// Check only. Distribution-managed runtimes are updated by the system package manager.
public static class JavaUpdates
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(8), UseCookies = false
    }) { MaxResponseContentBufferSize = 2 << 20, Timeout = TimeSpan.FromSeconds(15) };

    public static Version? ParseVersion(string value)
    {
        var prefix = Regex.Match(value, @"\A(?:\d+:)?(\d+(?:[._]\d+){1,3})").Groups[1].Value.Replace('_', '.');
        if (!Version.TryParse(prefix, out var version)) return null;
        return new(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));
    }

    public static async Task<Version?> Latest(JavaRuntime java, string vendor, CancellationToken ct)
    {
        var target = DesktopTarget.Current;
        if (target.Linux && java.Path.StartsWith("/usr/lib/jvm/", StringComparison.Ordinal) && java.Vendor.Contains("Debian") &&
            File.Exists("/usr/bin/apt-cache"))
        {
            using var tool = Process.Start(new ProcessStartInfo("/usr/bin/apt-cache")
            {
                ArgumentList = { "policy", $"openjdk-{java.Major}-jre-headless" },
                UseShellExecute = false, RedirectStandardOutput = true, Environment = { ["LC_ALL"] = "C" }
            }) ?? throw new IOException("无法查询本地软件包。");
            try
            {
                var result = await tool.StandardOutput.ReadToEndAsync(ct);
                await tool.WaitForExitAsync(ct);
                var version = Regex.Match(result, @"(?m)^\s*Candidate:\s*(\S+)").Groups[1].Value;
                return tool.ExitCode == 0 ? ParseVersion(version) : null;
            }
            catch (OperationCanceledException) { if (!tool.HasExited) tool.Kill(); throw; }
        }
        if (!JavaRuntimeCatalog.Distributions.ContainsKey(vendor) || !java.Supports(java.Major)) return null;
        var type = File.Exists(Path.Combine(Path.GetDirectoryName(java.Path)!, target.Windows ? "javac.exe" : "javac")) ? "jdk" : "jre";
        var os = target.Family == DesktopFamily.MacOS ? "macos" : target.MinecraftOS;
        var url = $"https://api.foojay.io/disco/v3.0/packages?version={java.Major}&latest=available" +
                  $"&operating_system={os}&architecture={target.JavaArch}&archive_type={target.Archive}&release_status=ga&directly_downloadable=true&distro={vendor}&package_type={type}";
        var packages = JObject.Parse(await Client.GetStringAsync(url, ct))["result"] as JArray;
        return packages?.OfType<JObject>().Where(row => (string?)row["distribution"] == vendor &&
            (string?)row["operating_system"] == os && target.MatchesArchitecture((string?)row["architecture"]) &&
            (string?)row["package_type"] == type && (string?)row["release_status"] == "ga")
            .Select(row => ParseVersion((string?)row["java_version"] ?? ""))
            .Where(ver => ver?.Major == java.Major).Max();
    }
}
