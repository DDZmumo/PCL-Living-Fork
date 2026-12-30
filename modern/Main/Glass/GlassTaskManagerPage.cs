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

/// <summary>Native glass view for the loader tasks and their transfer metrics.</summary>
internal sealed class GlassTaskManagerPage : ContentControl
{
    private readonly TaskManagerApplicationService _service;
    private readonly GlassPageResources _resources;
    private readonly StackPanel _cardsPanel = new();
    private readonly TextBlock _empty;
    private readonly Dictionary<Guid, GlassTaskCard> _cards = new();
    private bool _primed;
    internal GlassTaskSidebar Sidebar { get; } = new();
    internal ScrollViewer Scroll { get; }
    internal TaskTransferMetrics Metrics { get; private set; }
    internal bool HasItems => _cards.Count > 0;

    internal GlassTaskManagerPage(TaskManagerApplicationService service)
    {
        _service = service;
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        _resources = new GlassPageResources(this);
        _empty = PlainText(LauncherText.Get("当前没有进行中的任务"));
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.Margin = new Thickness(0, 24, 0, 0);
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        var stack = new StackPanel();
        stack.Children.Add(_empty);
        stack.Children.Add(_cardsPanel);
        Scroll = new ScrollViewer
        {
            Content = stack,
            Style = StyleOf("GlassPresentationScrollViewer"),
            Margin = new Thickness(0, 6, 0, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Content = Scroll;
        Loaded += (_, _) => _resources.ApplyPalette();
    }

    internal void Open()
    {
        _primed = false;
        Scroll.ScrollToTop();
        _service.ResetRates();
        Refresh();
    }

    internal void RefreshPalette() => _resources.ApplyPalette();

    internal void Refresh()
    {
        RefreshPalette();
        IReadOnlyList<TaskManagerItem> items = _service.ReadItems();
        var present = items.Select(item => item.OperationId).ToHashSet();
        foreach (Guid id in _cards.Keys.Where(id => !present.Contains(id)).ToArray())
        {
            _cardsPanel.Children.Remove(_cards[id].View);
            _cards.Remove(id);
        }

        var added = new List<UIElement>();
        for (int index = 0; index < items.Count; index++)
        {
            TaskManagerItem item = items[index];
            if (!_cards.TryGetValue(item.OperationId, out GlassTaskCard? card))
            {
                card = new GlassTaskCard(item, PlainText,
                    GlassControls.Command(LauncherText.Get("取消"), size: GlassControls.Size.Inline),
                    GlassPageResources.Plate, "GlassPresentationDangerText", (_, id) => {
                        _service.CloseOrCancel(id);
                        Refresh();
                    });
                _cards.Add(item.OperationId, card);
                _cardsPanel.Children.Insert(index, card.View);
                added.Add(card.View);
            }
            card.Update(item);
        }

        if (_primed && added.Count > 0) StaggeredEntrance.Play(added);
        _primed = true;
        _empty.Visibility = HasItems ? Visibility.Collapsed : Visibility.Visible;
        Metrics = _service.SampleTransfers(items);
        Sidebar.Refresh(Metrics);
    }

    private Style StyleOf(string key) => _resources.Style(key);
    private TextBlock PlainText(string? text) => _resources.Text(text);
}

/// <summary>Transfer metrics and progress for the task manager sidebar.</summary>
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
            content.Children.Add(Caption(LauncherText.Get(names[index])));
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

    internal void Refresh(TaskTransferMetrics metrics)
    {
        double value = metrics.Progress;
        _percent.Text = value >= 1 ? "100 %" : (value * 100).ToString("F2") + " %";
        _values["下载速度"].Text = StringUtils.FormatByteSize(metrics.DownloadRate) + "/s";
        _values["读取速度"].Text = StringUtils.FormatByteSize(metrics.ReadRate) + "/s";
        _values["写入速度"].Text = StringUtils.FormatByteSize(metrics.WriteRate) + "/s";
        _values["剩余文件"].Text = metrics.RemainingFiles + (metrics.DownloadCountEstimated ? "*" : "");
        if (Math.Abs(value - _target) < .0005) return;
        _target = value;
        _motion.Retarget(value);
    }
}
