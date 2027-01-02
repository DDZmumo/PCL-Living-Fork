// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

/// <summary>Only the host and opaque reviewed ticket go into the script.</summary>
public sealed class UnixLaunchScript(DesktopFamily family) : ILaunchScriptPlatform
{
    private string FileName => family switch
    {
        DesktopFamily.Linux => "PCLLF.Linux",
        DesktopFamily.MacOS => "PCLLF.Desktop.MacOS",
        _ => throw new PlatformNotSupportedException()
    };
    public string Extension => family == DesktopFamily.MacOS ? "command" : "sh";

    public string LocateHost()
    {
        var host = Path.Combine(AppContext.BaseDirectory, FileName);
        ValidateLocal(host);
        if (DesktopTarget.Current.Family != family || Environment.ProcessPath != host || !File.Exists(host))
            throw new IOException($"请从 {FileName} 独立宿主打开后导出。");
        return host;
    }

    public void ValidateLocal(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal) ||
            path.Any(char.IsControl) || path.Split('/').Any(part => part is ".." or "."))
            throw new IOException("脚本仅支持本机绝对路径。");
    }

    public string Render(string host, string key)
    {
        ValidateLocal(host);
        if (Path.GetFileName(host) != FileName) throw new IOException("启动器路径无效。");
        _ = LaunchScriptExport.Parse(key);
        // POSIX single quotes are literal. Close/reopen them around an
        // apostrophe. No JVM, player or game text is ever evaluated by sh.
        string quoted = "'" + host.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
        return "#!/bin/sh\nexec " + quoted + " " + LaunchScriptExport.Command + " " + key + "\n";
    }
}
