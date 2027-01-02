// SPDX-License-Identifier: MPL-2.0
using System.IO;
using System.Runtime.CompilerServices;
using PCLCS.Platform;

namespace PCL;

internal static class LauncherWebP
{
    // Resolve Imazen only at the first WebP decode. The first frontend supplies its own embedded payload.
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Prepare() => WindowsWebP.Prepare(typeof(Imazen.WebP.SimpleDecoder).Assembly, static () => {
        string file = Path.Combine(ModBase.PathPure.Value, "libwebp.dll");
        ModBase.ExtractResources(file, "libwebp64");
        return file;
    });
}
