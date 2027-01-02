// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Windows;

namespace PCL;

internal static partial class LauncherMarkup
{
    internal static string ExpandContentTokens(string text) => ExpandPublicTokens(text, WebUtility.HtmlEncode);

    static partial void ApplyPageStyle(FrameworkElement root) => ClassicGlassBridge.Apply(root, liveCardBrush: true);
}
