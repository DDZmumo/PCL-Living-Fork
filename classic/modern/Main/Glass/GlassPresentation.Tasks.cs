// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCL;

public sealed partial class GlassPresentationSession
{
    /// <summary>The optional glass projection uses the same operations as the classic task cards.</summary>
    private Node ProjectTaskManager(PageSpeedRight source)
    {
        var stack = new StackPanel();
        var root = new ScrollViewer
        {
            Content = stack,
            Style = Style("GlassPresentationScrollViewer"),
            Margin = new Thickness(0, 6, 0, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        var empty = PlainText("当前没有进行中的任务"); empty.HorizontalAlignment = HorizontalAlignment.Center; empty.Margin = new Thickness(0, 24, 0, 0);
        empty.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        stack.Children.Add(empty);
        var list = new StackPanel();
        stack.Children.Add(list);

        var cards = new Dictionary<Guid, GlassTaskCard>();
        bool primed = false;
        var node = new Node(root);
        node.Pull = () =>
        {
            var items = LauncherApplicationServices.TaskManager.ReadItems();
            var present = items.Select(item => item.OperationId).ToHashSet();
            foreach (Guid gone in cards.Keys.Where(id => !present.Contains(id)).ToList())
            {
                list.Children.Remove(cards[gone].View);
                cards.Remove(gone);
            }
            var added = new List<UIElement>();
            for (int index = 0; index < items.Count; index++)
            {
                var item = items[index];
                if (!cards.TryGetValue(item.OperationId, out var card))
                {
                    var button = new Button { Content = LauncherText.Get("取消"), Style = Style("GlassPresentationButton"), Height = 28,
                        MinWidth = 28, Padding = new Thickness(12, 0, 12, 0), FontSize = 12.5 };
                    card = new GlassTaskCard(item, value => PlainText(value), button, Plate, "GlassPresentationDanger",
                        (clicked, id) => {
                            if (!Live(clicked)) return;
                            LauncherApplicationServices.TaskManager.CloseOrCancel(id);
                            Refresh();
                        });
                    cards.Add(item.OperationId, card);
                    list.Children.Insert(index, card.View);
                    added.Add(card.View);
                }
                card.Update(item);
            }
            if (primed && added.Count > 0) StaggeredEntrance.Play(added);
            primed = true;
            empty.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        };
        return node;
    }

    private static GlassSurface Plate(UIElement child, Thickness margin)
    {
        var plate = new GlassSurface { Child = child, CornerRadius = new CornerRadius(14), Padding = new Thickness(20, 16, 20, 18), Margin = margin, BorderThickness = new Thickness(.7), BlurRadius = 24, TintOpacity = 1, HighlightOpacity = 0 };
        plate.SetResourceReference(Border.BackgroundProperty, "GlassPresentationFill");
        plate.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        return plate;
    }
}

/// <summary>
/// Task manager sidebar: overall progress with a progress line and the transfer metrics, read from the values the
/// original task page computes every tick (总进度 / 下载速度 / 读写速度 / 剩余文件).
/// </summary>
internal sealed class GlassTaskSidebar : Grid
{
    private readonly TextBlock _percent;
    private readonly Border _fill;
    private readonly ScaleTransform _fillScale = new(0, 1);
    private readonly SpringMotion _motion;
    private readonly Dictionary<string, TextBlock> _values = new();
    private double _target = -1;

    internal GlassTaskSidebar()
    {
        Margin = new Thickness(12, 4, 12, 0);
        // Top: overall progress at its own size. Below: the metrics share all remaining height equally, as tiles.
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        var head = new StackPanel();
        head.Children.Add(Caption(LauncherText.Get("总进度")));
        _percent = Value(28); _percent.Margin = new Thickness(0, 2, 0, 0);
        head.Children.Add(_percent);
        var bar = new Grid { Height = 4, Margin = new Thickness(0, 10, 0, 14) };
        var track = new Border { CornerRadius = new CornerRadius(2) };
        track.SetResourceReference(Border.BackgroundProperty, "GlassOutlineBrush");
        _fill = new Border { CornerRadius = new CornerRadius(2), RenderTransform = _fillScale, RenderTransformOrigin = new Point(0, .5) };
        _fill.SetResourceReference(Border.BackgroundProperty, "GlassAccentBrush");
        bar.Children.Add(track); bar.Children.Add(_fill);
        head.Children.Add(bar);
        Children.Add(head);

        var tiles = new Grid();
        Grid.SetRow(tiles, 1);
        string[] names = { "下载速度", "读取速度", "写入速度", "剩余文件" };
        for (int index = 0; index < names.Length; index++)
        {
            tiles.RowDefinitions.Add(new RowDefinition { MinHeight = 52 });
            var tile = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 0, index == names.Length - 1 ? 12 : 8) };
            tile.SetResourceReference(Border.BackgroundProperty, "GlassSelectedBrush");
            var content = new Grid { VerticalAlignment = VerticalAlignment.Center };
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.Children.Add(Caption(names[index]));
            TextBlock value = Value(20); value.Margin = new Thickness(0, 2, 0, 0); value.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetRow(value, 1); content.Children.Add(value);
            tile.Child = content;
            Grid.SetRow(tile, index); tiles.Children.Add(tile);
            _values[names[index]] = value;
        }
        Children.Add(tiles);
        _motion = new SpringMotion(this, 0, value => _fillScale.ScaleX = Math.Clamp(value, 0, 1), new SpringParameters(.4, 1));
    }

    private static TextBlock Caption(string text)
    {
        var caption = new TextBlock { Text = text, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "GlassSecondaryTextBrush");
        return caption;
    }

    private static TextBlock Value(double size)
    {
        var value = new TextBlock { Text = "-", FontSize = size, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        value.SetResourceReference(TextBlock.ForegroundProperty, "GlassTextBrush");
        return value;
    }

    internal void Refresh(PageSpeedLeft left)
    {
        _percent.Text = left.LabProgress.Text;
        _values["下载速度"].Text = left.LabSpeed.Text;
        _values["读取速度"].Text = left.LabReadSpeed.Text;
        _values["写入速度"].Text = left.LabWriteSpeed.Text;
        _values["剩余文件"].Text = left.LabFile.Text;
        double value = left.OverallProgress;
        if (Math.Abs(value - _target) < .0005) return;
        _target = value;
        _motion.Retarget(value);
    }
}
