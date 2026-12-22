// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PCLCS;

// LF Controls/ModDependencyIcon.vb at f4aa0fae62c3ee8af24c81e61844c8fdd13c8983,
// unchanged through the C016 starting tree; MPL-2.0 for PCLLF-original code. PCL 5ef81e4 has no equivalent.
// CE 1a7653127d578efdb2a9388999a3fdc67d9e49d5 MyLocalModItem.xaml.cs was reviewed
// for C#/WPF image construction only (CE Plain Craft Launcher 2/LICENCE; MPL-2.0 for PCLLF-original code); no CE cache policy is used.
public static class ModDependencyIconFiles {
    public static string? NestedIcon(string? metadataPath, string? icon) {
        if (string.IsNullOrWhiteSpace(icon) || string.IsNullOrEmpty(metadataPath)) return null;
        int separator = metadataPath.LastIndexOf('!');
        return separator < 0 ? null : metadataPath[..(separator + 1)] + icon;
    }

    // Read-only archive access; eager decoding owns the pixels before both streams close.
    // The original has no shared icon cache: graph-level caching remains in its own controller.
    public static ImageSource? Read(string? fileName, string? entryName) {
        if (string.IsNullOrEmpty(fileName) || string.IsNullOrEmpty(entryName) || entryName!.Length > 2048) return null;
        string name = entryName.Replace('\\', '/');
        string[] parts = name.Split('!');
        if (parts.Length > 5 || parts.Any(path => path.Contains(':') || path.Split('/').Any(part => part is ".." or "" or ".")) ||
            parts.SkipLast(1).Any(path => !path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))) return null;
        try {
            if ((File.GetAttributes(fileName!) & FileAttributes.ReparsePoint) != 0) return null;
            using FileStream input = new(fileName!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var data = ReadEntry(input, parts, 0, 32 * 1024 * 1024);
            if (data == null) return null;
            BitmapImage image = new();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = 32;
            image.StreamSource = data;
            image.EndInit();
            image.Freeze();
            return image;
        } catch { return null; }
    }

    // Same archive chain as the inspected metadata. Bound both actual reads and the
    // cumulative expanded size, never extract a file or scan unrelated nested jars.
    private static MemoryStream? ReadEntry(Stream input, string[] parts, int index, int budget) {
        using var archive = InstanceResourcePackageRules.OpenRead(input, leaveOpen: true);
        var entry = archive.GetEntry(parts[index]);
        bool image = index == parts.Length - 1;
        int limit = Math.Min(budget, (image ? 4 : 16) * 1024 * 1024);
        if (entry == null || entry.Length <= 0 || entry.Length > limit) return null;
        byte[] bytes = new byte[(int)entry.Length];
        using (Stream source = entry.Open()) {
            source.ReadExactly(bytes);
            if (source.ReadByte() != -1) return null;
        }
        if (image) return new MemoryStream(bytes, writable: false);
        using var nested = new MemoryStream(bytes, writable: false);
        return ReadEntry(nested, parts, index + 1, budget - bytes.Length);
    }
}
