// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using Microsoft.Win32.SafeHandles;

namespace PCLLF.Wpf.Glass;

// Independent Dev experiments. Setting the environment variable cannot bypass
// the per-window policy, software mode, or the absence of embedded resources.
public static class DevComposition {
    internal const string Resource = "PCLLF.Native.pcllf_composition.dll";
    private static readonly string? Override = Environment.GetEnvironmentVariable("PCLLF_D3D");
    // Unset means follow Prefer GPU. A named override isolates individual benchmark paths.
    internal static readonly bool FollowPreference = string.IsNullOrWhiteSpace(Override);
    private static readonly string Choice = FollowPreference ? "all" : Override!.Trim().ToLowerInvariant();
    private static bool Available => UiEffects.Available && RuntimeInformation.ProcessArchitecture == Architecture.X64 &&
        typeof(DevComposition).Assembly.GetManifestResourceInfo(Resource) != null;
    public static bool VideoRequested { get; } = (Choice is "video" or "both" or "all") && Available;
    // The regular GPU path keeps both interactive page trees in the WPF compositor.
    // Explicit page/both/all profiles still measure the separate native snapshot path.
    public static bool RetainedPages { get; } = FollowPreference && Available;
    public static bool PageRequested { get; } = !FollowPreference && (Choice is "page" or "both" or "all") && Available;
    public static bool RailRequested { get; } = (Choice is "rail" or "motion" or "all") && Available;
    public static bool ModalRequested { get; } = (Choice is "modal" or "motion" or "all") && Available;
    internal static bool StaticRequested { get; } = Choice == "static" && Available;
    // Keep the default decoder isolated. Importing a DXGI texture requires an in-process reader.
    internal static bool ImportRequested { get; } = VideoRequested && !FollowPreference && Environment.GetEnvironmentVariable("PCLLF_D3D_DECODE") != "upload";
    internal static bool Eligible(DependencyObject? owner) => owner != null && UiEffects.CanUseShader(owner);
}

internal static class CompositionNative {
    private const string Library = "pcllf_composition";
    private static readonly Lazy<nint> Module = new(Load);
    static CompositionNative() => NativeLibrary.SetDllImportResolver(typeof(CompositionNative).Assembly,
        (name, _, _) => name == Library ? Module.Value : 0);

    private static nint Load() {
        using var source = typeof(DevComposition).Assembly.GetManifestResourceStream(DevComposition.Resource)
            ?? throw new DllNotFoundException();
        byte[] bytes = new byte[checked((int)source.Length)];
        source.ReadExactly(bytes);
        var hash = SHA256.HashData(bytes);
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PCL Living Fork", "Native", Convert.ToHexString(hash));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, Library + ".dll");
        if (!File.Exists(path)) {
            var temp = Path.Combine(directory, Path.GetRandomFileName());
            try {
                File.WriteAllBytes(temp, bytes);
                try { File.Move(temp, path); }
                catch (IOException) when (File.Exists(path)) { } // Concurrent window or launcher.
            } finally { File.Delete(temp); }
        }
        using var check = File.OpenRead(path);
        if (check.Length != bytes.Length || !SHA256.HashData(check).AsSpan().SequenceEqual(hash))
            throw new InvalidDataException("Invalid Dev composition component.");
        return NativeLibrary.Load(path, typeof(DevComposition).Assembly, DllImportSearchPath.System32);
    }

    internal sealed class Device : SafeHandleZeroOrMinusOneIsInvalid {
        public Device() : base(true) { }
        internal readonly TextureSlots Textures = new();
        protected override bool ReleaseHandle() {
            var value = handle;
            ui_v1_destroy(ref value);
            return true;
        }
    }

    [DllImport(Library)] internal static extern int ui_video_create(int w, int h, int fw, int fh, nint monitor, out Device device);
    [DllImport(Library)] private static extern void ui_v1_destroy(ref nint device);
    [DllImport(Library)] internal static extern nint ui_v1_surface(Device device, int index);
    [DllImport(Library)] internal static extern int ui_v1_submit(Device device, VideoWallpaperBuffers.FrameBuffer data,
        int size, int stride, [In] int[] radii, int count, out double gpuMs);
    internal sealed class TextureSlots {
        // One producer. Consumers release their leases on presentation, cancellation
        // and queue eviction. The native array has exactly the same upper bound.
        private readonly int[] _used = new int[6];
        internal int Rent() {
            for (int i = 0; i < _used.Length; i++)
                if (System.Threading.Interlocked.Exchange(ref _used[i], 1) == 0) return i;
            throw new InvalidOperationException("Video texture queue exceeded its bound.");
        }
        internal void Return(int index) => System.Threading.Volatile.Write(ref _used[index], 0);
    }

    [DllImport(Library)] internal static extern int ui_video_manager(Device device, nint attributes);
    [DllImport(Library)] internal static extern int ui_video_copy(Device device, nint sample, int slot, int w, int h);
    [DllImport(Library)] internal static extern int ui_video_submit(Device device, int slot, [In] int[] radii, int count, out double gpuMs);
    [DllImport(Library)] internal static extern int page_prepare(out nint page);
    [DllImport(Library)] internal static extern int page_attach(nint page, nint hwnd);
    [DllImport(Library)] internal static extern int page_show(nint page, [In] byte[] data, int size,
        int width, int height, float x, float y, [In] float[] poses, int count);
    [DllImport(Library)] internal static extern int page_hide(nint page);
    [DllImport(Library)] internal static extern void page_destroy(nint page);
}
