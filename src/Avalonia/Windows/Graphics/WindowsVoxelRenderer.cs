// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using PCLLF.Desktop.Backend;
using PCLLF.WorldPreview.Core.VoxelEngine;
using PCLLF.WorldPreview.Gpu;

namespace PCLLF.Host.Windows;

/// <summary>D3D11 ray tracing into a private BGRA target. The readback is the
/// presentation boundary. No HWND, swap chain, WPF surface or dispatcher is
/// held across frames. Scene uploads and staging buffers survive camera moves.</summary>
internal sealed class WindowsVoxelRenderer : IAcceleratedVoxelRenderer
{
    private readonly D3D11Native.Device device = D3D11Native.Device.Create(offscreen: true);
    private VoxelSceneCompiler? scene;

    private WindowsVoxelRenderer() => scene = new(device);
    public string Name => "D3D11";
    internal bool IsDisposed => device.IsClosed;

    internal static WindowsVoxelRenderer Create()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("D3D11 · Windows x64");
        if (Environment.GetEnvironmentVariable("PCLLF_MAP_FORCE_CPU") == "1")
            throw new NotSupportedException("PCLLF_MAP_FORCE_CPU=1");
        if (Environment.GetCommandLineArgs().Contains("--software", StringComparer.OrdinalIgnoreCase))
            throw new NotSupportedException("--software");
        return new();
    }

    public VoxelFrame Render(IVoxelVolume volume, FrameView view, double scale, VoxelQuality quality,
        IVoxelBackground? background, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(scene == null, this);
        if (volume is not (ChunkedVoxelVolume or BoundedVoxelVolume) || background != null)
            throw new NotSupportedException("D3D11 · IVoxelVolume / IVoxelBackground");
        var b = volume.Bounds;
        // The shared shader's traversal loop has a fixed upper bound. A large
        // sparse projection must not silently lose the back of the model.
        if ((long)b.MaxX - b.MinX + b.MaxY - b.MinY + b.MaxZ - b.MinZ + 3 > 3072)
            throw new NotSupportedException("D3D11 · >3072 voxels/ray");
        if (!double.IsFinite(scale) || scale <= 0 || view.Width * scale > 4096 || view.Height * scale > 4096)
            throw new ArgumentOutOfRangeException(nameof(scale));
        int w = Math.Max(1, (int)Math.Round(view.Width * scale));
        int h = Math.Max(1, (int)Math.Round(view.Height * scale));
        scene.Draw(volume, view, w, h, quality, null, token);
        // Drain submitted work before letting another frame reuse these buffers,
        // even if the caller canceled during the draw.
        var pixels = device.Read(w, h);
        token.ThrowIfCancellationRequested();
        return new(pixels, w, h);
    }

    public void Dispose()
    {
        scene = null;
        device.Dispose();
    }
}
