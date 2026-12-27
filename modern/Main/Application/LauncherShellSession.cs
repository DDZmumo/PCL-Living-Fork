// SPDX-License-Identifier: MPL-2.0
namespace PCL;

internal static partial class LauncherShellSession
{
    internal static void Start(Application app)
    {
        // The window's loaded animation releases this guard after its first frame.
        ModAnimation.AniControlEnabled++;
        var window = new FormMain();
        app.MainWindow = window;
        window.Show();
    }
}
