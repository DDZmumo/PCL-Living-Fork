// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PCLCS;

// LF Controls/ModDependencyImpactView.vb at f4aa0fae62c3ee8af24c81e61844c8fdd13c8983,
// unchanged at the C016 start; MPL-2.0 for PCLLF-original code. No PCL 5ef81e4 counterpart exists.
// CE 1a7653127d578efdb2a9388999a3fdc67d9e49d5 ModCompDependency.cs was reviewed
// (CE Plain Craft Launcher 2/LICENCE; MPL-2.0 for PCLLF-original code); platform candidates remain references, not new hard constraints.
public static class ModDependencyImpactViewController<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile, TItem>
    where TContext : ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile>.ContextData, new()
    where TMod : ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile>.ModData, new()
    where TDependency : ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile>.DependencyData, new()
    where TEdge : ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile>.EdgeData, new()
    where TIssue : ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile>.IssueData, new()
    where TImpact : ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile>.ImpactData, new()
    where TReport : ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile>.ReportData, new()
    where TOnlineProject : ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile>.OnlineProjectData, new()
    where TOnlineDependency : ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile>.OnlineDependencyData, new()
    where TOnlineFile : ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile>.OnlineFileData, new()
    where TItem : ModDependencyImpactItemData, new() {
    public const double PreferredWidth = 880;

    public static List<TItem> Collect(TReport report, IEnumerable<string> paths) =>
        ModDependencyImpactItemData.Group<TItem>(
            ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport,
                TOnlineProject, TOnlineDependency, TOnlineFile>.RemovalEvidence(report, paths), FilePathKey);

    public static void Build(Grid view, Grid cards, List<TItem> items, string actionName, Func<ImageSource> defaultIcon) {
        view.Height = Math.Min(600, Math.Max(300, 130 + Math.Ceiling(items.Count / 2.0) * 96));
        view.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        view.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        // Lead: the question being asked, with how many mods are affected directly and only indirectly.
        var chips = ModDependencyImpactItemData.Summary(items).Select(chip =>
            ModDependencyVisuals.Chip(chip.Text, chip.Caution ? ModDependencyTone.Caution : ModDependencyTone.Danger)).ToList();
        var tone = items.Any(item => item.IsDefinite) ? ModDependencyTone.Danger : ModDependencyTone.Caution;
        view.Children.Add(ModDependencyVisuals.Lead("!", tone, "以下 " + items.Count + " 个模组可能受影响。仍然" + actionName + "所选模组吗？", chips,
            "请检查操作后新增的依赖问题，待核对项表示目前无法确认。"));
        cards.ColumnDefinitions.Add(new ColumnDefinition()); cards.ColumnDefinitions.Add(new ColumnDefinition());
        ScrollViewer scroll = new() { Content = cards, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        scroll.SetResourceReference(FrameworkElement.StyleProperty, "GlassPresentationScrollViewer");
        Grid.SetRow(scroll, 1); view.Children.Add(scroll);
        for (int index = 0; index < items.Count; index++) {
            if (index % 2 == 0) cards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            TItem entry = items[index];
            Border box = ModDependencyVisuals.Card(entry.Icon ?? defaultIcon(), entry.Name, string.Join("\r\n", entry.Reasons),
                entry.IsDefinite && entry.IsDirect ? ModDependencyTone.Danger : ModDependencyTone.Caution, entry, entry.FileName);
            Grid.SetColumn(box, index % 2); Grid.SetRow(box, index / 2); cards.Children.Add(box);
        }
    }

    private static string FilePathKey(string path) => ModDependencyInspection<TContext, TMod, TDependency, TEdge, TIssue, TImpact, TReport, TOnlineProject, TOnlineDependency, TOnlineFile>.FilePathKey(path);
}
