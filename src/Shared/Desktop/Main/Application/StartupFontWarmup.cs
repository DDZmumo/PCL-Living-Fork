// SPDX-License-Identifier: MPL-2.0
using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using MeloongCore;

namespace PCL;

internal static class StartupFontWarmup
{
    // Warm WPF's UI font without enumerating unrelated or stale system font entries (#150).
    internal static void Run() => TryWarmUp(
        () => _ = new FormattedText("", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(SystemFonts.MessageFontFamily, SystemFonts.MessageFontStyle,
                SystemFonts.MessageFontWeight, FontStretches.Normal), 96d, new ModBase.MyColor(), ModBase.DPI),
        () => Environment.SetEnvironmentVariable("windir", Environment.GetEnvironmentVariable("SystemRoot"), EnvironmentVariableTarget.User),
        error => Logger.Warn(error, "WPF 字体预加载失败，继续启动"));

    internal static void TryWarmUp(Action load, Action repairWindowsDirectory, Action<Exception> warn)
    {
        try
        {
            try { load(); }
            catch (UriFormatException)
            {
                // Keep the original windir workaround (#3467) and retry at most once.
                repairWindowsDirectory();
                load();
            }
        }
        catch (Exception error) when (error is IOException or FileFormatException or UnauthorizedAccessException or UriFormatException)
        {
            warn(error);
        }
    }
}
