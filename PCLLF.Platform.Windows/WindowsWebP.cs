// SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PCLCS.Platform;

/// <summary>The two Windows frontends share Imazen. Its native resolver can be installed only once per assembly.</summary>
[SupportedOSPlatform("windows")]
public static class WindowsWebP
{
    private static readonly ConditionalWeakTable<Assembly, object> Bound = new();

    public static void Prepare(Assembly decoder, Func<string> extract)
    {
        lock (Bound) {
            if (Bound.TryGetValue(decoder, out _)) return;
            string path = extract();
            if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("WebP 需要使用绝对路径。");
            nint module = NativeLibrary.Load(path);
            try {
                NativeLibrary.SetDllImportResolver(decoder, (name, _, _) =>
                    name.Equals("libwebp", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("libwebp.dll", StringComparison.OrdinalIgnoreCase) ? module : IntPtr.Zero);
            } catch {
                NativeLibrary.Free(module);
                throw;
            }
            // Cached P/Invoke entry points need the handle until process exit. No frontend callbacks are retained.
            Bound.Add(decoder, new object());
        }
    }
}
