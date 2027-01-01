// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using PCLCS;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.WorkspaceLayout;

namespace PCLLF.Modern;

internal sealed partial class SettingsPages : WorkspacePage
{
    private Control SidebarColorSettings()
    {
        var scene = Wallpaper.Scene(vm);
        var saved = Data.SidebarCustomColors ??= [];
        string original = Data.SidebarColor ?? "wallpaper";
        var draft = WallpaperPalette.Parse(original, out var start) ? start :
            WallpaperPalette.Parse(saved.FirstOrDefault(), out var recent) ? recent :
            scene?.Palette.Colors.FirstOrDefault() is { A: > 0 } seed ? seed : Color.Parse("#4586CC");

        var samples = new WrapPanel();
        var presets = new WrapPanel();
        var recentColors = new WrapPanel();
        var status = Hint("");
        var undo = new Button { Content = LauncherText.Get("撤销"), Classes = { "slim" } };
        var indicator = new Border { CornerRadius = new CornerRadius(7), Height = 30, Width = 30 };
        var preview = Leading(indicator, status, 6);
        var editor = Edit("#RRGGBB");
        editor.Width = 112;
        editor.MaxLength = 7;
        AutomationProperties.SetName(editor, LauncherText.Get("自定义颜色色值"));
        var plane = new ColorPlane { Height = 108, Focusable = true };
        AutomationProperties.SetName(plane, LauncherText.Get("饱和度与明度"));
        var hue = new Slider { Classes = { "hue" }, Minimum = 0, Maximum = 359, SmallChange = 1, LargeChange = 15 };
        Pages.Launch.SettingDragHint(hue, () => $"{hue.Value:0}°");
        AutomationProperties.SetName(hue, LauncherText.Get("色相"));
        var rainbow = new LinearGradientBrush { StartPoint = new(0, .5, RelativeUnit.Relative), EndPoint = new(1, .5, RelativeUnit.Relative) };
        for (int i = 0; i <= 6; i++) rainbow.GradientStops.Add(new GradientStop(HsvColor.FromHsv(60 * i % 360, 1, 1).ToRgb(), i / 6d));
        var stripe = new Border { Background = rainbow, CornerRadius = new(4), Height = 8, Margin = new Thickness(8, 0) };
        var sample = new Border { Width = 40, Height = 33, CornerRadius = new(6) };
        var save = new Button { Content = LauncherText.Get("保存并应用"), Classes = { "slim", "primary" } };
        var remove = new Button { Content = LauncherText.Get("删除颜色"), Classes = { "slim" } };
        var actions = new WrapPanel();
        actions.Children.AddRange([sample, editor, save, remove]);
        foreach (var child in actions.Children) child.Margin = new Thickness(0, 0, 8, 4);
        var picker = Stack(Text("我的颜色", 13, true), recentColors, plane, new Grid { Children = { stripe, hue } }, actions);
        var intensity = Setting("染色强度", "从主题原色逐渐过渡到所选颜色。",
            AppearanceSlider("导航栏染色强度", Data.SidebarStrength, 100, v =>
            {
                Data.SidebarStrength = v;
                scene?.ApplySettings();
            }), 300);
        string[] labels = [LauncherText.Get("跟随壁纸"), LauncherText.Get("主题原色"), LauncherText.Get("指定颜色")];
        var mode = Combo(labels);
        AutomationProperties.SetName(mode, LauncherText.Get("导航栏配色"));
        var summary = Pair(preview, undo);
        var suggestions = Stack(Text("壁纸取色", 13, true), samples);
        var edits = Stack(suggestions, Text("预设", 13, true), presets, picker);
        var editorArea = Stack(summary, mode, edits);
        editorArea.Margin = new Thickness(0, 14, 0, 12);
        var section = SectionBox("导航栏配色", editorArea, intensity);
        bool syncing = false;
        bool? showPalette = null, showIntensity = null;

        void UpdateDraft(Color value, bool typed = false, bool updatePlane = true)
        {
            syncing = true;
            draft = value;
            string hex = WallpaperPalette.Hex(draft);
            if (!typed) editor.Text = hex;
            if (updatePlane)
            {
                var hsv = value.ToHsv();
                hue.Value = hsv.H;
                plane.Set(hsv.H, hsv.S, hsv.V);
            }
            sample.Background = new SolidColorBrush(value);
            remove.IsVisible = saved.Contains(hex, StringComparer.OrdinalIgnoreCase);
            save.IsEnabled = true;
            syncing = false;
        }

        void Commit()
        {
            if (!WallpaperPalette.Parse(editor.Text, out var color)) return;
            string hex = WallpaperPalette.Hex(color);
            saved.RemoveAll(s => string.Equals(s, hex, StringComparison.OrdinalIgnoreCase));
            saved.Insert(0, hex);
            if (saved.Count > 16) saved.RemoveRange(16, saved.Count - 16);
            Select(hex);
        }

        void Select(string selection)
        {
            var previous = Data.SidebarColor ?? "wallpaper";
            Data.SidebarColor = selection;
            if (!vm.TrySave()) Data.SidebarColor = previous;
            if (WallpaperPalette.Parse(Data.SidebarColor, out var color)) UpdateDraft(color);
            scene?.ApplySettings();
            RebuildColors();
        }

        void Swatch(WrapPanel container, Color color)
        {
            string hex = WallpaperPalette.Hex(color);
            var button = Btn(hex, () => Select(hex));
            button.Background = new SolidColorBrush(color);
            button.Content = null;
            button.Width = button.Height = 31;
            button.Padding = default;
            button.Margin = new Thickness(0, 0, 7, 6);
            button.CornerRadius = new CornerRadius(8);
            button.BorderBrush = new SolidColorBrush(color.ToHsv().V > .65 ? Colors.Black : Colors.White);
            button.BorderThickness = new Thickness(string.Equals(hex, Data.SidebarColor, StringComparison.OrdinalIgnoreCase) ? 2 : 0);
            ToolTip.SetTip(button, hex);
            AutomationProperties.SetName(button, hex);
            container.Children.Add(button);
        }

        void RebuildColors()
        {
            syncing = true;
            var colors = scene?.Palette.Colors ?? [];
            var selection = Data.SidebarColor;
            bool custom = WallpaperPalette.Parse(selection, out var color);
            bool neutral = string.Equals(selection, "default", StringComparison.OrdinalIgnoreCase);
            mode.SelectedIndex = neutral ? 1 : custom ? 2 : 0;
            if (!custom) color = colors.FirstOrDefault();
            indicator.IsVisible = !neutral && color.A != 0;
            indicator.Background = new SolidColorBrush(color);
            status.Text = labels[mode.SelectedIndex] + (indicator.IsVisible ? "  " + WallpaperPalette.Hex(color) : "");
            undo.IsVisible = selection != original;
            if (showIntensity != !neutral)
            {
                Reveal(intensity, !neutral, !showIntensity.HasValue);
                showIntensity = !neutral;
            }
            suggestions.IsVisible = colors.Length > 0;
            samples.Children.Clear();
            foreach (var tone in colors) Swatch(samples, tone);
            presets.Children.Clear();
            foreach (string hex in new[] { "#EE6472", "#F39056", "#EDBE4D", "#56AD78", "#21AAA1", "#4586CC", "#756BE3", "#C369C2", "#A0A4AD" })
                Swatch(presets, Color.Parse(hex));
            recentColors.Children.Clear();
            foreach (var hex in saved.Take(16))
                if (WallpaperPalette.Parse(hex, out var tone)) Swatch(recentColors, tone);
            recentColors.IsVisible = recentColors.Children.Count > 0;
            remove.IsVisible = saved.Contains(WallpaperPalette.Hex(draft), StringComparer.OrdinalIgnoreCase);
            syncing = false;
            if (showPalette != custom)
            {
                Reveal(edits, custom, !showPalette.HasValue);
                if (custom && showPalette.HasValue) Cascade(edits.Children);
                showPalette = custom;
            }
        }

        undo.Click += (_, _) => Select(original);
        save.Click += (_, _) => Commit();
        remove.Click += (_, _) =>
        {
            string hex = WallpaperPalette.Hex(draft);
            saved.RemoveAll(s => string.Equals(s, hex, StringComparison.OrdinalIgnoreCase));
            vm.Save();
            RebuildColors();
        };
        mode.SelectionChanged += (_, _) =>
        {
            if (syncing || mode.SelectedIndex < 0) return;
            Select(mode.SelectedIndex switch { 0 => "wallpaper", 1 => "default", _ => WallpaperPalette.Hex(draft) });
        };
        editor.TextChanged += (_, _) =>
        {
            if (syncing) return;
            if (!WallpaperPalette.Parse(editor.Text, out var color))
            {
                save.IsEnabled = false;
                remove.IsVisible = false;
            }
            else if (color != draft) UpdateDraft(color, typed: true);
            else save.IsEnabled = true;
        };
        Enter(editor, () => { Commit(); return Task.CompletedTask; });
        plane.Changed += value => UpdateDraft(value, updatePlane: false);
        hue.ValueChanged += (_, _) => { if (!syncing) plane.SetHue(hue.Value); };
        UpdateDraft(draft);
        RebuildColors();
        if (scene != null)
        {
            section.AttachedToVisualTree += (_, _) => { scene.PaletteChanged += RebuildColors; RebuildColors(); };
            section.DetachedFromVisualTree += (_, _) => scene.PaletteChanged -= RebuildColors;
        }
        return section;
    }

    // The colour square is drawn with gradients. It needs neither an image
    // allocation on drag nor a native picker. Arrow keys move in one-percent steps.
    private sealed class ColorPlane : Control
    {
        private double hue, saturation, value;
        private bool pressed;
        private readonly LinearGradientBrush white = new()
        {
            StartPoint = new(0, .5, RelativeUnit.Relative), EndPoint = new(1, .5, RelativeUnit.Relative),
            GradientStops = { new(Colors.White, 0), new(Color.FromArgb(0, 255, 255, 255), 1) }
        };
        private readonly LinearGradientBrush black = new()
        {
            StartPoint = new(.5, 0, RelativeUnit.Relative), EndPoint = new(.5, 1, RelativeUnit.Relative),
            GradientStops = { new(Color.FromArgb(0, 0, 0, 0), 0), new(Colors.Black, 1) }
        };
        public event Action<Color>? Changed;
        public void Set(double h, double s, double v)
        {
            (hue, saturation, value) = (h, Math.Clamp(s, 0, 1), Math.Clamp(v, 0, 1));
            InvalidateVisual();
        }
        public void SetHue(double h) => Change(h, saturation, value);
        private void Change(double h, double s, double v)
        {
            Set(h, s, v);
            Changed?.Invoke(HsvColor.FromHsv(hue, saturation, value).ToRgb());
        }
        private void Pick(Point point) => Change(hue, point.X / Math.Max(1, Bounds.Width), 1 - point.Y / Math.Max(1, Bounds.Height));

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            pressed = true;
            Focus();
            e.Pointer.Capture(this);
            Pick(e.GetPosition(this));
            e.Handled = true;
        }
        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (pressed) Pick(e.GetPosition(this));
        }
        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (pressed) e.Pointer.Capture(null);
            pressed = false;
        }
        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            pressed = false;
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return;
            Change(hue, saturation + (e.Key == Key.Left ? -.01 : e.Key == Key.Right ? .01 : 0),
                value + (e.Key == Key.Down ? -.01 : e.Key == Key.Up ? .01 : 0));
            e.Handled = true;
        }
        public override void Render(DrawingContext context)
        {
            var rect = new Rect(Bounds.Size);
            using var clip = context.PushClip(new RoundedRect(rect, 8, 8, 8, 8));
            context.FillRectangle(new SolidColorBrush(HsvColor.FromHsv(hue, 1, 1).ToRgb()), rect);
            context.FillRectangle(white, rect);
            context.FillRectangle(black, rect);
            var point = new Point(saturation * rect.Width, (1 - value) * rect.Height);
            context.DrawEllipse(null, new Pen(Brushes.Black, 3), point, 6, 6);
            context.DrawEllipse(null, new Pen(Brushes.White, 2), point, 6, 6);
        }
    }
}
