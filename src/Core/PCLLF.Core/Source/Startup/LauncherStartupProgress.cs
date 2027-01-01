// SPDX-License-Identifier: MPL-2.0
namespace PCLCS.Startup;

// The original WindowMotion stages are shared; the hosts choose how to paint them.
public static class LauncherStartupProgress
{
    public static double Fraction(bool folders, bool selection, bool workspace) =>
        selection && workspace ? 1 : (folders ? .25 : 0) + (selection ? .5 : 0) + (workspace ? .25 : 0);
}
