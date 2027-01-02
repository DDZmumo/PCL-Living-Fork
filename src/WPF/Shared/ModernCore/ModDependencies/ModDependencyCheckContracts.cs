// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PCLCS;

/// <summary>Only the existing LF custom controls and typed platform reads cross this boundary.</summary>
public sealed class ModDependencyCheckViewHost<TVersion, TIssue, TCard> where TCard : FrameworkElement {
    public Func<TVersion, string?> VersionDisplay = null!;
    public Func<TIssue, string> IssueKey = null!;
    public Func<string, Thickness, TCard> CreateCard = null!;
    public Action<TCard, UIElement> AddCardChild = null!;
    public Action<TCard, UIElement> CollapseDetails = null!;
    public Action<TCard> EnsureCaption = null!;
    public Func<UIElement, ScrollViewer> CreateScroll = null!;
    public Func<string, Thickness, FrameworkElement> CreateWarningHint = null!;
    public Func<ImageSource> DefaultIcon = null!;
}

public class ModDependencyImpactItemData {
    public string? Name, FileName;
    public ImageSource? Icon;
    public List<string> Reasons = new();
    public IReadOnlyList<ModRemovalEvidence> Evidence { get; private set; } = [];
    public bool IsDirect => Evidence.Any(reason => reason.IsDirect);
    public bool IsDefinite => Evidence.Any(reason => reason.IsDefinite);

    internal static List<TItem> Group<TItem>(IEnumerable<ModRemovalEvidence> evidence, Func<string, string> pathKey)
        where TItem : ModDependencyImpactItemData, new() {
        var result = new List<TItem>();
        foreach (var file in evidence.GroupBy(item => pathKey(item.RootPath), StringComparer.OrdinalIgnoreCase)) {
            var first = file.First();
            var reasons = file.Distinct().ToArray();
            result.Add(new TItem {
                FileName = first.RootPath, Name = first.Name, Icon = ModDependencyIconFiles.Read(first.RootPath, first.IconPath),
                Evidence = reasons, Reasons = reasons.Select(reason => reason.Display).Distinct().ToList()
            });
        }
        return result;
    }

    internal static IEnumerable<(string Text, bool Caution)> Summary<TItem>(IReadOnlyList<TItem> items)
        where TItem : ModDependencyImpactItemData {
        int direct = items.Count(item => item.IsDirect);
        int review = items.Count(item => !item.IsDefinite);
        if (direct > 0) yield return ($"直接影响 {direct} 个", false);
        if (direct < items.Count) yield return ($"间接影响 {items.Count - direct} 个", true);
        if (review > 0) yield return ($"其中待核对 {review} 个", true);
    }
}
