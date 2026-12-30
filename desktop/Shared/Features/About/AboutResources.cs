// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.IO;

namespace PCL;

/// <summary>Resolve every image, license and source file in the assembly which owns this view.</summary>
internal static class AboutResources
{
    private static readonly string Root = "/" + typeof(AboutResources).Assembly.GetName().Name + ";component/";
    internal static Uri Component(string path) => new(Root + path, UriKind.Relative);
    internal static string Avatar(string file) => "pack://application:,,," + Root + "Images/Heads/" + file;

    internal static Stream Open(string path) =>
        System.Windows.Application.GetResourceStream(Component(path))?.Stream
        ?? throw new InvalidOperationException("Missing embedded resource: " + path);
}
