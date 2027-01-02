// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.Desktop.Backend;

public enum LaunchPhase
{
    Checking, Files, Backups, Dependencies, Arguments, Natives, Preparing, Starting, Created, Window, Resources, Ready
}

public readonly record struct LaunchProgress(LaunchPhase Phase, Transfer? Transfer = null)
{
    // LF weights: Java 4, files 15, save checks and mods 1 each,
    // arguments and natives 2 each, pre-launch 1, process 2, window and finalization 1 each.
    // Once the JVM is running the only completion signal is its own ready event.
    internal static double Fraction(Transfer? item) => item is { Total: > 0 }
        ? Math.Clamp(item.Done / (double)item.Total, 0, 1) : 0;

    public double Level => Phase switch
    {
        LaunchPhase.Checking => 4d / 30,
        LaunchPhase.Files => (4 + 15 * Fraction(Transfer)) / 30,
        LaunchPhase.Backups => 19d / 30,
        LaunchPhase.Dependencies => (20 + Fraction(Transfer)) / 30,
        LaunchPhase.Arguments => 21d / 30,
        LaunchPhase.Natives => 23d / 30,
        LaunchPhase.Preparing => 25d / 30,
        LaunchPhase.Starting => 26d / 30,
        LaunchPhase.Created => 28d / 30,
        LaunchPhase.Window => 28.5 / 30,
        LaunchPhase.Resources => 29d / 30,
        LaunchPhase.Ready => 1d,
        _ => 0
    };

    public static double Java(Transfer item) => 4 * Fraction(item) / 30;
    public static string Format(double progress)
    {
        progress = double.IsFinite(progress) ? Math.Clamp(progress, 0, 1) : 0;
        int hundredths = progress == 1 ? 10000 : Math.Min(9999, (int)((decimal)progress * 10000));
        return (hundredths / 100d).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "%";
    }
}

internal sealed class LaunchTransfer(IProgress<LaunchProgress>? status, LaunchPhase phase) : IProgress<Transfer>
{
    public void Report(Transfer value) => status?.Report(new(phase, value));
}
