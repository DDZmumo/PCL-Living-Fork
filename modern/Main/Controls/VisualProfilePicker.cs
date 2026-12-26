// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PCLCS;
using Icon = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>The same keyboard-accessible profile choices, painted with each shell's live theme.</summary>
public sealed class VisualProfilePicker : StackPanel
#if PCLLF_CLASSIC
    , ISettingControl
#endif
{
    private readonly TextBlock _description;
    private readonly RadioButton[] _buttons = new RadioButton[3];
    private bool _reading;
    private VisualProfile _selected = VisualProfiles.Default;

    private static string Palette(string modern, string classic) =>
#if PCLLF_CLASSIC
        classic;
#else
        modern;
#endif

    public VisualProfilePicker()
    {
        AutomationProperties.SetAutomationId(this, VisualProfiles.Key);
        AutomationProperties.SetName(this, LauncherText.Get("视觉效果"));
        var choices = new UniformGrid { Columns = 3 };
        Children.Add(choices);
        _description = new TextBlock {
            Margin = new Thickness(1, 9, 1, 0), FontSize = 12.5, TextWrapping = TextWrapping.Wrap
        };
        _description.SetResourceReference(TextBlock.ForegroundProperty, Palette("GlassPresentationSecondary", "ColorBrushGray1"));
        Children.Add(_description);
        var template = new ControlTemplate(typeof(RadioButton)) {
            VisualTree = new FrameworkElementFactory(typeof(ContentPresenter))
        };
        Add(VisualProfile.Quality, "极致视觉", "M9,1 Q9,8 1,10 Q9,11 9,19 Q10,11 17,10 Q10,8 9,1 Z M16,1 V6 M13.5,3.5 H18.5");
        Add(VisualProfile.Balanced, "均衡模式", "M2,5 H7 M11,5 H18 M2,15 H11 M15,15 H18 M7,5 A2,2 0 1 1 11,5 A2,2 0 1 1 7,5 M11,15 A2,2 0 1 1 15,15 A2,2 0 1 1 11,15");
        Add(VisualProfile.Performance, "性能模式", "M11.5,1 L3,11 H9 L8.5,19 L17,8.5 H11 Z");
        Loaded += (_, _) => Refresh();
        Refresh();

        void Add(VisualProfile id, string title, string geometry)
        {
            int index = (int)id;
            var icon = new Icon { Data = Geometry.Parse(geometry), Width = 20, Height = 20,
                StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            var text = new TextBlock { Text = LauncherText.Get(title), FontSize = 14, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var panel = new DockPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Children = { icon, text } };
            var face = new Border { CornerRadius = new CornerRadius(PaletteRadius), BorderThickness = new Thickness(1), Padding = new Thickness(6, 8, 6, 8),
                Child = panel };
            var button = _buttons[index] = new RadioButton {
                Template = template, Content = face, MinHeight = 40, Cursor = Cursors.Hand,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(index == 0 ? 0 : 4, 0, index == 2 ? 0 : 4, 0), ToolTip = Describe(id)
            };
            AutomationProperties.SetName(button, text.Text);
            AutomationProperties.SetHelpText(button, Describe(id));
            AutomationProperties.SetAutomationId(button, VisualProfiles.Key + "." + id);
            choices.Children.Add(button);
            void Paint()
            {
                bool selected = button.IsChecked == true;
                bool hover = button.IsMouseOver && button.IsEnabled;
                bool highContrast = SystemParameters.HighContrast;
                object ink = highContrast ? (selected ? SystemColors.HighlightTextBrushKey : SystemColors.WindowTextBrushKey)
                    : selected ? Palette("GlassPresentationOnAccent", "ColorBrush2") : Palette("GlassPresentationText", "ColorBrush1");
                object faceBrush = highContrast ? (selected ? SystemColors.HighlightBrushKey : SystemColors.WindowBrushKey)
                    : selected ? Palette("GlassPresentationAccent", "ColorBrush8")
                    : hover ? Palette("GlassPresentationHover", "ColorBrushBg1") : Palette("GlassPresentationField", "ColorBrushSemiTransparent");
                object edge = highContrast ? SystemColors.WindowTextBrushKey :
                    selected ? Palette("GlassPresentationAccent", "ColorBrush3") :
                    hover || button.IsKeyboardFocused ? Palette("GlassPresentationFocusEdge", "ColorBrush5") :
                    Palette("GlassPresentationControlStroke", "ColorBrush6");
                face.SetResourceReference(Border.BackgroundProperty, faceBrush);
                face.SetResourceReference(Border.BorderBrushProperty, edge);
                icon.SetResourceReference(Icon.StrokeProperty, ink);
                text.SetResourceReference(TextBlock.ForegroundProperty, ink);
                face.Opacity = button.IsEnabled ? button.IsPressed ? .78 : 1 : .6;
            }
            button.PreviewMouseLeftButtonDown += (_, _) => face.Opacity = .78;
            button.PreviewMouseLeftButtonUp += (_, _) => face.Opacity = 1;
            button.LostMouseCapture += (_, _) => Paint();
            button.MouseEnter += (_, _) => Paint();
            button.MouseLeave += (_, _) => Paint();
            button.GotKeyboardFocus += (_, _) => Paint();
            button.LostKeyboardFocus += (_, _) => Paint();
            button.IsEnabledChanged += (_, _) => Paint();
            button.Checked += (_, _) => Paint();
            button.Unchecked += (_, _) => Paint();
            button.Loaded += (_, _) => Paint();
            button.Click += (_, _) => Choose(id);
            button.PreviewKeyDown += (_, e) => {
                int delta = e.Key switch { Key.Left or Key.Up => -1, Key.Right or Key.Down => 1, _ => 0 };
                if (delta == 0) return;
                e.Handled = true;
                int next = (index + delta + _buttons.Length) % _buttons.Length;
                _buttons[next].Focus();
                Choose((VisualProfile)next);
            };
            Paint();
        }
    }

#if PCLLF_CLASSIC
    private const double PaletteRadius = 5;
    public void RefreshSetting(string value) => Refresh();
    public string GetCurrentSetting() => ((int)_selected).ToString(System.Globalization.CultureInfo.InvariantCulture);
#else
    private const double PaletteRadius = 9;
#endif
    private static string Describe(VisualProfile profile) => LauncherText.Get(profile switch {
        VisualProfile.Quality => "完整磨砂与动效，动态壁纸和音乐频谱最高 60 帧。适合追求细节的设备。",
        VisualProfile.Performance => "关闭面板磨砂和频谱，暂停动态壁纸，精简界面动效。背景音乐仍可播放。",
        _ => "保留磨砂、切页和列表动效，动态壁纸和音乐频谱最高 30 帧。推荐日常使用。"
    });

    internal void Refresh()
    {
        PackPolicyPanel.ApplySetting(this, VisualProfiles.Key);
        var value = VisualProfiles.Normalize(Settings.Get<int>(VisualProfiles.Key));
        if (_selected == value && _buttons[(int)value].IsChecked == true) return;
        _reading = true;
        try {
            _selected = value;
            _buttons[(int)value].IsChecked = true;
            _description.Text = Describe(value);
        } finally { _reading = false; }
    }

    private void Choose(VisualProfile profile)
    {
        if (_reading || !IsEnabled || !IsLoaded) return;
        if (!PackGuard.ProtectsSetting(VisualProfiles.Key) && profile != _selected)
            Settings.Set(VisualProfiles.Key, (int)profile);
        Refresh();
    }
}
