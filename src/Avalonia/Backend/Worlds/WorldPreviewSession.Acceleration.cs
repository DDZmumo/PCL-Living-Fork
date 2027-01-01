// SPDX-License-Identifier: MPL-2.0
using PCLLF.WorldPreview.Core.VoxelEngine;

namespace PCLLF.Desktop.Backend;

/// <summary>One offscreen device per active preview. The session serializes all
/// calls, including disposal. Render must return a complete premultiplied BGRA
/// frame, or throw so the same camera can be traced on the CPU.</summary>
public interface IAcceleratedVoxelRenderer : IVoxelFrameRenderer, IDisposable
{
    string Name { get; }
}

public sealed partial class WorldPreviewSession
{
    private Func<IAcceleratedVoxelRenderer>? createRenderer;
    private IAcceleratedVoxelRenderer? accelerator;
    private string? fallbackReason;

    // Attach a factory before publishing the session. Never initialize a device
    // for a 2D map, a backgrounded document or a canceled open.
    public void ConfigureVoxelRenderer(Func<IAcceleratedVoxelRenderer>? factory)
    {
        rendering.Wait();
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            ReleaseRenderer();
            createRenderer = factory;
            fallbackReason = null;
        }
        finally { rendering.Release(); }
    }

    public void ReleaseVoxelResources()
    {
        rendering.Wait();
        try { ReleaseRenderer(); }
        finally { rendering.Release(); }
    }

    private void ReleaseRenderer()
    {
        var previous = accelerator;
        accelerator = null;
        previous?.Dispose();
    }

    private VoxelFrame RenderVoxels(IVoxelVolume volume, FrameView frame, VoxelQuality quality, CancellationToken token)
    {
        if (createRenderer != null && fallbackReason == null)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                accelerator ??= createRenderer();
                var result = accelerator.Render(volume, frame, 1, quality, null, token);
                if (result.Width != frame.Width || result.Height != frame.Height ||
                    result.Pixels.Length != frame.Width * frame.Height)
                    throw new InvalidDataException(nameof(VoxelFrame));
                return result;
            }
            catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested)
            {
                // A removed device or unsupported model should cost one failed
                // attempt per session, not one attempt per animation frame.
                var cause = error.GetBaseException();
                fallbackReason = cause is NotSupportedException ? cause.Message :
                    $"{cause.GetType().Name} 0x{cause.HResult:X8}";
                System.Diagnostics.Trace.TraceWarning("Voxel preview CPU fallback: {0}", fallbackReason);
                ReleaseRenderer();
            }
        }
        return VoxelRayRenderer.Shared.Render(volume, frame, 1, quality, null, token);
    }
}
