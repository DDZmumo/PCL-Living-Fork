// SPDX-License-Identifier: MPL-2.0
using System;
using System.Diagnostics;
using System.IO;

namespace PCLCS.Startup;

// Shared with the original LauncherLanguage. A restart waits for the old
// session and never replays the arguments used to install or launch a game.
public static class LauncherRestartCommand
{
    public static ProcessStartInfo Create(string? executable, string? assembly)
    {
        if (string.IsNullOrEmpty(executable) || !Path.IsPathFullyQualified(executable))
            throw new InvalidOperationException();
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(assembly) || !Path.IsPathFullyQualified(assembly))
                throw new InvalidOperationException();
            start.ArgumentList.Add(assembly);
        }
        start.ArgumentList.Add("--wait");
        return start;
    }
}
