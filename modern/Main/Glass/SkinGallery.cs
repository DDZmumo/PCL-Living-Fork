// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PCLCS.Applications;

namespace PCL;

/// <summary>Local library thumbnails shared by the classic and workbench account pages.</summary>
internal static class SkinGallery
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

    internal static async Task LoadAsync(SkinLibraryApplicationService library, SkinLibraryEntry entry,
        FrameworkElement tile, Image picture, CancellationToken token,
        Dictionary<string, (uint[] Pixels, BitmapSource Texture, SkinModel Model)> skins,
        Dictionary<string, BitmapSource> capes, Action ready, uint[]? cachedPixels = null)
    {
        try
        {
            await Workers.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var result = await Task.Run<(BitmapSource Image, BitmapSource? Texture, uint[]? Pixels)>(() =>
                {
                    if (cachedPixels != null)
                        return (GlassSkinTexture.FrontViewLayered(cachedPixels, entry.Model), null, null);
                    var texture = library.LoadTexture(entry.Id, entry.Kind);
                    token.ThrowIfCancellationRequested();
                    if (entry.Kind == SkinTextureKind.Cape)
                        return (GlassSkinTexture.CapeFront(texture), texture, null);
                    var pixels = GlassSkinTexture.Normalise(texture);
                    return (GlassSkinTexture.FrontViewLayered(pixels, entry.Model), texture, pixels);
                }, token).ConfigureAwait(false);

                // A model change replaces just this tile. Never publish an older preview
                // into its replacement's cache, even when both share the same file ID.
                await picture.Dispatcher.InvokeAsync(() =>
                {
                    if (token.IsCancellationRequested || tile.Parent is null) return;
                    if (result.Texture is { } texture)
                    {
                        if (result.Pixels is { } pixels)
                        {
                            lock (skins) skins[entry.Id] = (pixels, texture, entry.Model);
                        }
                        else capes[entry.Id] = texture;
                    }
                    picture.Source = result.Image;
                    if (cachedPixels is null) ready();
                }, DispatcherPriority.Background, token).Task.ConfigureAwait(false);
            }
            finally { Workers.Release(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { Logger.Info(error, "读取皮肤预览失败：" + entry.Name); }
    }
}
