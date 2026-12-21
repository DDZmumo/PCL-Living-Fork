// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using PCLLF.Wpf.Glass;
using Path = System.Windows.Shapes.Path;

namespace PCL;

internal sealed class GlassSearchField : Grid
{
    private const double ClearWidth = 28;
    private const double SearchWidth = 52;
    private const double ActionInset = 2;
    private readonly TextBox _input;
    private readonly TextBlock _hint;
    private readonly Action _search;

    // Text changes wait for typing to settle. Enter and filter toggles consume any pending search.
    internal static GlassSearchField Debounced(TextBox input, string placeholder, Action search, Action? invalidate = null)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, input.Dispatcher) { Interval = TimeSpan.FromMilliseconds(350) };
        var field = new GlassSearchField(input, placeholder, () => { timer.Stop(); search(); }, live: true);
        timer.Tick += (_, _) => field.Submit();
        input.TextChanged += (_, _) => {
            timer.Stop();
            invalidate?.Invoke();
            timer.Start();
        };
        input.Unloaded += (_, _) => timer.Stop();
        return field;
    }

    internal void Submit() => _search();

    internal GlassSearchField(TextBox input, string placeholder, Action search, bool frosted = false, Action? afterClear = null, bool live = false)
    {
        _input = input;
        _search = search;
        GlassPageLayout.PreserveRowSize(this);
        var resources = GlassPageResources.GetSharedResources();
        input.Style = (Style)resources["GlassPresentationSearchBox"];
        input.Padding = new Thickness(32, 0, ClearWidth + (live ? 0 : SearchWidth) + ActionInset + 4, 0);

        if (frosted)
        {
            var frost = new GlassSurface {
                CornerRadius = GlassControls.ControlRadius, BorderThickness = new Thickness(), BlurRadius = 24,
                TintOpacity = 1, HighlightOpacity = 0, IsHitTestVisible = false
            };
            frost.SetResourceReference(Border.BackgroundProperty, "GlassPresentationFill");
            Children.Add(frost);
        }

        var magnifier = new Path {
            Data = Geometry.Parse("M7,2 A5,5 0 1 1 6.99,2 M11,11 L16,16"), Width = 14, Height = 14,
            Stretch = Stretch.Uniform, StrokeThickness = 1.4, Margin = new Thickness(10, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
        };
        magnifier.SetResourceReference(Shape.StrokeProperty, "GlassPresentationSecondary");
        _hint = new TextBlock {
            Style = (Style)resources["GlassPresentationTextStyle"], TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(33, 0, input.Padding.Right, 0)
        };
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        SetPlaceholder(placeholder);
        GlassPageResources.BindTextPlaceholder(input, _hint);

        var clear = GlassControls.Close("清空搜索", ClearWidth, 11);
        var buttonStyle = (Style)resources["GlassPresentationIconButton"];
        var submit = new Button {
            Content = LauncherText.Get("搜索"), Style = buttonStyle, Width = SearchWidth, Height = ClearWidth, FontSize = 13,
            Visibility = live ? Visibility.Collapsed : Visibility.Visible,
            ToolTip = LauncherText.Get("搜索（Enter）")
        };
        AutomationProperties.SetName(submit, LauncherText.Get("搜索"));

        void UpdateClear() => clear.Visibility = input.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateClear();
        input.TextChanged += (_, _) => UpdateClear();
        clear.Click += (_, _) =>
        {
            if (!input.IsEnabled || input.IsReadOnly || input.Text.Length == 0) return;
            input.Clear();
            input.Focus();
            afterClear?.Invoke();
        };
        submit.Click += (_, _) => { if (input.IsEnabled) Submit(); };
        input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None || !input.IsEnabled) return;
            e.Handled = true;
            Submit();
        };

        Children.Add(input);
        Children.Add(magnifier);
        Children.Add(_hint);
        Children.Add(new StackPanel {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, ActionInset, 0),
            Children = { clear, submit }
        });
    }

    internal void SetPlaceholder(string text)
    {
        _hint.Text = text;
        AutomationProperties.SetName(_input, text);
    }
}
