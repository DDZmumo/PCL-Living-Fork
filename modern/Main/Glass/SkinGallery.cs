// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PCLCS.Applications;

namespace PCL;

/// <summary>Viewport thumbnails and selected textures shared by the classic and workbench account pages.</summary>
internal sealed class SkinGallery
{
    // Bound WIC decoding and large temporary pixel buffers, including during a refresh.
    private static readonly SemaphoreSlim Workers = new(2, 2);

    internal static async Task ImportAsync(SkinLibraryApplicationService library, string[] files,
        SkinTextureKind kind, Action<string> select)
    {
        try
        {
            var result = await Task.Run(() => library.Import(files, kind));
            if (result.Entries.Count > 0)
            {
                select(result.Entries[^1].Id);
                ModMain.Hint("已导入 " + result.Entries.Count + " 个" + (kind == SkinTextureKind.Skin ? "皮肤" : "披风"), ModMain.HintType.Green);
            }
            foreach (SkinImportError error in result.Errors.Take(3))
                ModMain.Hint(System.IO.Path.GetFileName(error.File) + "：" + error.Message, ModMain.HintType.Red);
        }
        catch (Exception error) { ModMain.Hint("导入失败：" + error.Message, ModMain.HintType.Red); }
    }

    private static readonly HttpClient CapeHttp = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly WrapPanel _grid;
    private readonly Action _refreshViewer;
    // Queue thumbnails here, so a newly selected model only waits for the two
    // in-flight decodes, not for every remaining tile in the viewport.
    private readonly SemaphoreSlim _thumbnails = new(2, 2);
    private readonly Dictionary<FrameworkElement, Tile> _tiles = new();
    private ScrollViewer? _scroll;
    private SkinLibraryApplicationService _library = null!;
    private CancellationToken _token;
    private DispatcherOperation? _update;
    private int _first, _end;

    // One normalised skin and one full cape for the 3D viewer. The keys for capes
    // are either local file names or remote URIs, never the skin's file name.
    private Selection<(uint[] Pixels, SkinModel Model)>? _skin;
    private SkinModel? _model;
    private Selection<BitmapSource>? _cape;

    internal SkinGallery(WrapPanel grid, Action refreshViewer)
    {
        _grid = grid;
        _refreshViewer = refreshViewer;
        grid.Loaded += (_, _) => Schedule();
        grid.SizeChanged += (_, _) => Schedule();
        grid.IsVisibleChanged += (_, _) => { if (grid.IsVisible) Schedule(); else Disconnect(); };
        grid.Unloaded += (_, _) => Disconnect();
    }

    internal void Begin(SkinLibraryApplicationService library, CancellationToken token, bool refresh)
    {
        ClearTiles();
        // A tab switch can keep the current player and its model, never obsolete work.
        if (refresh || _skin?.Load.IsCompletedSuccessfully != true) { _skin?.Dispose(); _skin = null; }
        if (refresh || _cape?.Load.IsCompletedSuccessfully != true) { _cape?.Dispose(); _cape = null; }
        _library = library;
        _token = token;
    }

    internal void Close()
    {
        ClearTiles();
        _skin?.Dispose(); _skin = null;
        _cape?.Dispose(); _cape = null;
    }

    internal void ClearTiles()
    {
        Disconnect();
        _tiles.Clear();
    }

    internal void Track(FrameworkElement card, Image image, SkinLibraryEntry? entry = null, Uri? remote = null)
    {
        _tiles.Add(card, new Tile(image, entry, remote));
        Schedule();
    }

    internal void Remove(FrameworkElement card)
    {
        if (_tiles.Remove(card, out var tile)) tile.Release();
    }

    private sealed class Tile(Image image, SkinLibraryEntry? entry, Uri? remote)
    {
        internal readonly Image Image = image;
        internal readonly SkinLibraryEntry? Entry = entry;
        internal readonly Uri? Remote = remote;
        internal CancellationTokenSource? Work;

        internal void Release()
        {
            Work?.Cancel();
            Work?.Dispose();
            Work = null;
            Image.Source = null;
        }
    }

    private void Schedule()
    {
        if (_update is not null || _tiles.Count == 0 || !_grid.IsVisible || _token.IsCancellationRequested) return;
        _update = _grid.Dispatcher.InvokeAsync(UpdateViewport, DispatcherPriority.Loaded);
    }

    private void OnScroll(object sender, ScrollChangedEventArgs args) => Schedule();

    private void Disconnect()
    {
        _update?.Abort();
        _update = null;
        if (_scroll is not null) _scroll.ScrollChanged -= OnScroll;
        _scroll = null;
        ReleaseOutside(0, 0);
    }

    private void ReleaseOutside(int first, int end)
    {
        for (int i = _first; i < _end && i < _grid.Children.Count; i++)
            if ((i < first || i >= end) && _tiles.TryGetValue((FrameworkElement)_grid.Children[i], out var tile))
                tile.Release();
        _first = first;
        _end = end;
    }

    private void UpdateViewport()
    {
        _update = null;
        if (!_grid.IsVisible || _token.IsCancellationRequested || _tiles.Count == 0) return;
        if (_scroll is null)
        {
            // The classic scroll host also contains the preview and the import toolbar.
            DependencyObject? parent = _grid;
            while (parent is not null and not ScrollViewer) parent = VisualTreeHelper.GetParent(parent);
            if (parent is not ScrollViewer scroll) return;
            _scroll = scroll;
            scroll.ScrollChanged += OnScroll;
        }

        int count = _grid.Children.Count;
        if (count == 0 || _scroll.ViewportHeight <= 0 || _grid.ActualHeight <= 0 || _grid.ActualWidth <= 0)
        {
            ReleaseOutside(0, 0);
            return;
        }
        double top = _scroll.TranslatePoint(default, _grid).Y;
        double bottom = _scroll.TranslatePoint(new Point(0, _scroll.ViewportHeight), _grid).Y;
        Rect Slot(int index) => LayoutInformation.GetLayoutSlot((FrameworkElement)_grid.Children[index]);

        // WrapPanel arranges each row into slots of equal height. Search the actual
        // slots so DPI, selected borders and the optional no-cape tile all count.
        int first = 0, high = count;
        while (first < high)
        {
            int mid = (first + high) / 2;
            if (Slot(mid).Bottom <= top) first = mid + 1;
            else high = mid;
        }
        int end = first;
        while (end < count && Slot(end).Top < bottom) end++;
        int visibleFirst = first, visibleEnd = end;
        if (first > 0 && Slot(first - 1) is var above && above.Bottom + above.Height > top)
            while (first > 0 && Slot(first - 1).Top == above.Top) first--;
        if (end < count && Slot(end) is var below && below.Top - below.Height < bottom)
            while (end < count && Slot(end).Top == below.Top) end++;

        ReleaseOutside(first, end);
        Request(visibleFirst, visibleEnd);
        Request(first, visibleFirst);
        Request(visibleEnd, end);
    }

    private void Request(int first, int end)
    {
        for (int i = first; i < end; i++)
        {
            var card = (FrameworkElement)_grid.Children[i];
            if (!_tiles.TryGetValue(card, out var tile) || tile.Work is not null) continue;
            tile.Work = CancellationTokenSource.CreateLinkedTokenSource(_token);
            _ = LoadAsync(card, tile, tile.Work.Token);
        }
    }

    private sealed record Selection<T>(object Key, Task<T> Load, CancellationTokenSource Work) : IDisposable
    {
        public void Dispose() { Work.Cancel(); Work.Dispose(); }
    }

    private Selection<T>? Select<T>(Selection<T>? current, object? key, Func<CancellationToken, Task<T>> load)
    {
        if (Equals(current?.Key, key)) return current;
        current?.Dispose();
        if (key is null || _token.IsCancellationRequested) return null;
        var work = CancellationTokenSource.CreateLinkedTokenSource(_token);
        var task = load(work.Token);
        _ = PublishAsync(task, work.Token);
        return new(key, task, work);
    }

    private async Task PublishAsync(Task task, CancellationToken token)
    {
        try
        {
            await task.ConfigureAwait(false);
            await _grid.Dispatcher.InvokeAsync(_refreshViewer, DispatcherPriority.Background, token).Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { Logger.Info(error, "读取皮肤预览失败"); }
    }

    internal (uint[] Pixels, SkinModel Model)? Skin(string? id, SkinModel? model)
    {
        if (!Equals(_skin?.Key, id) || model.HasValue) _model = model;
        _skin = Select(_skin, id, token => DecodeAsync(() =>
        {
            if (model is { } known)
                return (GlassSkinTexture.Normalise(_library.LoadTexture(id!, SkinTextureKind.Skin)), known);
            var preview = _library.LoadPreview(id!, SkinTextureKind.Skin);
            return (GlassSkinTexture.Normalise(preview.Texture), preview.Model);
        }, token));
        if (_skin?.Load is not { IsCompletedSuccessfully: true } loaded) return null;
        return (loaded.Result.Pixels, _model ?? loaded.Result.Model);
    }

    internal BitmapSource? Cape(string? id = null, Uri? remote = null)
    {
        _cape = Select(_cape, (object?)remote ?? id, token => LoadCapeAsync(id, remote, token));
        return _cape?.Load is { IsCompletedSuccessfully: true } loaded ? loaded.Result : null;
    }

    private static async Task<T> DecodeAsync<T>(Func<T> decode, CancellationToken token)
    {
        await Workers.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(decode, token).ConfigureAwait(false); }
        finally { Workers.Release(); }
    }

    private async Task<BitmapSource> LoadCapeAsync(string? id, Uri? remote, CancellationToken token, bool thumbnail = false)
    {
        byte[]? bytes = remote is null ? null : await CapeHttp.GetByteArrayAsync(remote, token).ConfigureAwait(false);
        return await DecodeAsync(() =>
        {
            BitmapSource bitmap;
            if (bytes is null) bitmap = _library.LoadTexture(id!, SkinTextureKind.Cape);
            else
            {
                using var stream = new System.IO.MemoryStream(bytes);
                bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                bitmap.Freeze();
            }
            // Never queue a full HD texture behind other decodes just to crop it.
            token.ThrowIfCancellationRequested();
            return thumbnail ? CapeThumbnail(bitmap) : bitmap;
        }, token).ConfigureAwait(false);
    }

    private async Task<BitmapSource> ThumbnailAsync(Tile tile, CancellationToken token)
    {
        if (tile.Entry is { Kind: SkinTextureKind.Skin } skin)
        {
            uint[]? pixels = null;
            if (_skin is { } selected && Equals(selected.Key, skin.Id))
            {
                try { pixels = (await selected.Load.WaitAsync(token).ConfigureAwait(false)).Pixels; }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { } // Selection moved, tile still visible.
            }
            return await DecodeAsync(() =>
            {
                var skinPixels = pixels ?? GlassSkinTexture.Normalise(_library.LoadTexture(skin.Id, skin.Kind));
                token.ThrowIfCancellationRequested();
                return GlassSkinTexture.FrontViewLayered(skinPixels, skin.Model);
            }, token).ConfigureAwait(false);
        }

        BitmapSource? cape = null;
        if (_cape is { } chosen && Equals(chosen.Key, (object?)tile.Remote ?? tile.Entry?.Id))
        {
            try { cape = await chosen.Load.WaitAsync(token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        }
        if (cape is null)
            return await LoadCapeAsync(tile.Entry?.Id, tile.Remote, token, thumbnail: true).ConfigureAwait(false);
        return await DecodeAsync(() => CapeThumbnail(cape), token).ConfigureAwait(false);
    }

    private static BitmapSource CapeThumbnail(BitmapSource texture)
    {
        // A CroppedBitmap still owns the complete HD PNG. Copy only its front
        // face into an independent bitmap, capped at twice the card's size.
        int xUnit = texture.PixelWidth / 64, yUnit = texture.PixelHeight / 32;
        int w = 10 * xUnit, h = 16 * yUnit;
        int width = Math.Min(w, 120), height = Math.Min(h, 192);
        var pixels = new uint[w * h];
        var source = texture.Format == PixelFormats.Bgra32 ? texture : new FormatConvertedBitmap(texture, PixelFormats.Bgra32, null, 0);
        source.CopyPixels(new Int32Rect(xUnit, yUnit, w, h), pixels, w * 4, 0);
        if (width != w || height != h)
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++) pixels[y * width + x] = pixels[(y * h / height) * w + x * w / width];
        var thumbnail = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        thumbnail.Freeze();
        return thumbnail;
    }

    private async Task LoadAsync(FrameworkElement card, Tile tile, CancellationToken token)
    {
        bool IsCurrent() => !token.IsCancellationRequested && card.Parent == _grid &&
            (tile.Entry is null || Equals(card.Tag, tile.Entry.Id));
        try
        {
            // Read the current selection on the UI thread when a slot opens.
            await _thumbnails.WaitAsync(token);
            BitmapSource thumbnail;
            try { thumbnail = await ThumbnailAsync(tile, token).ConfigureAwait(false); }
            finally { _thumbnails.Release(); }
            await _grid.Dispatcher.InvokeAsync(() =>
            {
                if (!IsCurrent()) return;
                tile.Image.Source = thumbnail;
                tile.Image.ToolTip = null;
                AutomationProperties.SetHelpText(card, "");
            }, DispatcherPriority.Background, token).Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Logger.Info(error, "读取皮肤预览失败：" + tile.Entry?.Name);
            if (token.IsCancellationRequested || _grid.Dispatcher.HasShutdownStarted) return;
            try
            {
                await _grid.Dispatcher.InvokeAsync(() =>
                {
                    if (!IsCurrent()) return;
                    const string message = "预览加载失败，请检查 PNG 文件后刷新。";
                    var outline = new Pen(Brushes.DarkOrange, 2);
                    tile.Image.Source = new DrawingImage(new GeometryDrawing(null, outline,
                        Geometry.Parse("M12,2 L23,22 H1 Z M12,9 V15 M12,17 V19")));
                    tile.Image.ToolTip = message;
                    AutomationProperties.SetHelpText(card, message);
                }, DispatcherPriority.Background, token).Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
        }
    }
}
