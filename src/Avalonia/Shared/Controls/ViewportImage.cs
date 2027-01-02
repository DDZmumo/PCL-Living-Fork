// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace PCLLF.UI.Shared;

/// <summary>Own one thumbnail per attachment. The caller owns the fallback and supplies bounded image data.</summary>
internal static class ViewportImage
{
    public static void Load(Image image, CancellationToken lifetime, Func<CancellationToken, Task<byte[]?>> fetch)
    {
        var fallback = image.Source;
        CancellationTokenSource? pending = null;
        Bitmap? thumbnail = null;
        image.DetachedFromVisualTree += (_, _) =>
        {
            pending?.Cancel();
            image.Source = fallback;
            thumbnail?.Dispose();
            thumbnail = null;
        };
        image.AttachedToVisualTree += async (_, _) =>
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            pending = request;
            try
            {
                request.Token.ThrowIfCancellationRequested();
                var bytes = await fetch(request.Token);
                if (bytes == null || request.IsCancellationRequested || pending != request) return;
                using var stream = new MemoryStream(bytes, writable: false);
                image.Source = thumbnail = new Bitmap(stream);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
            finally { if (pending == request) pending = null; }
        };
    }
}
