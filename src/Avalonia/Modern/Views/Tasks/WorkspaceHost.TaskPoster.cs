// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLCS;
using PCLLF.Desktop.Backend;
using Figure = Avalonia.Controls.Shapes.Path;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    // Behind the scrolling task cards, with the lower strip left for the dev mark.
    private sealed class DownloadThreadPoster
    {
        internal readonly Grid View = new()
        {
            IsHitTestVisible = false, IsVisible = false, ColumnDefinitions = new("3*,2*"), RowDefinitions = new("2*,*")
        };
        private readonly TextBlock title = Text("下载线程", 20, true);
        private readonly Figure ink = new() { Stretch = Stretch.Fill };
        private readonly Figure outline = new()
        {
            Stretch = Stretch.Fill, Opacity = .34, StrokeThickness = 1.8, RenderTransform = new TranslateTransform(9, 9)
        };
        private readonly Grid number;
        private readonly Motion pop;
        private (int Active, int Limit) last;

        internal DownloadThreadPoster()
        {
            AutomationProperties.SetAutomationId(View, "Tasks.DownloadThreads");
            title.HorizontalAlignment = HorizontalAlignment.Right;
            title.Margin = new Thickness(0, 0, 4, 6);
            ink.Bind(Figure.FillProperty, new DynamicResourceExtension("Ink"));
            outline.Bind(Figure.StrokeProperty, new DynamicResourceExtension("Ink"));
            var scale = new ScaleTransform(1, 1);
            number = new Grid
            {
                Children = { outline, ink }, HorizontalAlignment = HorizontalAlignment.Right,
                RenderTransform = scale, RenderTransformOrigin = new(1, 1, RelativeUnit.Relative)
            };
            pop = new Motion(number, 1, .28, .55, v => scale.ScaleX = scale.ScaleY = v);
            var content = Lines(0, title, number);
            content.Margin = new Thickness(0, 0, 12, 12);
            var poster = new Viewbox
            {
                Child = content, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Stretch = Stretch.Uniform, MaxWidth = 212, MaxHeight = 100, Opacity = .52,
                Margin = new Thickness(0, 0, 0, 35)
            };
            Grid.SetColumn(poster, 1);
            Grid.SetRow(poster, 1);
            View.Children.Add(poster);
        }

        internal void Update(DesktopTransfer? transfer, bool animate)
        {
            var sample = transfer?.DownloadThreads ?? default;
            if (last == sample) return;
            last = sample;
            View.IsVisible = sample.Limit > 0;
            if (!View.IsVisible)
            {
                pop.To(1, true);
                ink.Data = outline.Data = null;
                AutomationProperties.SetName(View, "");
                return;
            }
            AutomationProperties.SetName(View, $"{title.Text} {sample.Active} / {sample.Limit}");
            string active = sample.Active.ToString(CultureInfo.InvariantCulture);
            string limit = "/" + sample.Limit.ToString(CultureInfo.InvariantCulture);
            var face = new Typeface(App.InterfaceFont,
                FontStyle.Normal, FontWeight.Bold, FontStretch.Normal);
            var text = new FormattedText(active + limit, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                face, 150, Brushes.Black);
            text.SetFontSize(96, active.Length, limit.Length);
            var geometry = text.BuildGeometry(default);
            if (geometry == null) { View.IsVisible = false; return; }
            number.Width = geometry.Bounds.Width;
            number.Height = geometry.Bounds.Height;
            ink.Data = outline.Data = geometry;
            pop.To(animate ? 1.055 : 1, true);
            if (animate) pop.To(1);
        }
    }
}
