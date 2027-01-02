// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using PCLLF.Modern;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckInputParity(Window window, Workbench vm)
    {
        var savedFocus = window.FocusManager?.GetFocusedElement() as InputElement;
        var field = new TextBox { PlaceholderText = "游戏窗口标题" };
        var version = new ComboBox { IsEditable = true, ItemsSource = new[] { "1.20.1", "1.21.1" } };
        var choice = new ComboBox
        {
            Width = 164,
            ItemsSource = Enumerable.Range(1, 60).Select(i => $"Java {i} " + new string('x', 120)).ToArray(),
            SelectedIndex = 0
        };
        var slider = new Slider { Minimum = 0, Maximum = 20, SmallChange = 1, Value = 3 };
        var page = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 8,
                Children = { field, version, choice, slider, new Border { Height = 420 } }
            }
        };
        var host = new Window
        {
            Title = "输入和选择", Width = 380, Height = 290, Content = page,
            RequestedThemeVariant = vm.Dark ? ThemeVariant.Dark : ThemeVariant.Light,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        using var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        static T Part<T>(Control c, string name) where T : Control =>
            c.GetVisualDescendants().OfType<T>().Single(part => part.Name == name);
        static void Type(TextBox box, string text) =>
            box.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = text });
        static void KeyDown(Control target, Key key) =>
            target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
        void Wheel(Control target)
        {
            var root = TopLevel.GetTopLevel(target)!;
            target.RaiseEvent(new PointerWheelEventArgs(target, pointer, root,
                target.TranslatePoint(new Point(8, 8), root)!.Value, 1, new PointerPointProperties(),
                KeyModifiers.None, new Vector(0, -1)));
        }
        try
        {
            host.Show(window);
            await Until(() => slider.IsLoaded && choice.IsLoaded, "load input templates");
            host.UpdateLayout();
            var hint = Part<TextBlock>(field, "PART_Placeholder");
            var line = Part<Border>(field, "FocusLine");
            Check(field.Focus(NavigationMethod.Tab) && line.Opacity == 1 && !hint.IsVisible, "input focus and hint");
            var presenter = field.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().Single();
            bool submitted = false, dismissed = false;
            host.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Source != field) return;
                submitted |= e.Key == Key.Enter;
                dismissed |= e.Key == Key.Escape;
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            presenter.PreeditText = "shi li";
            KeyDown(field, Key.Enter);
            KeyDown(field, Key.Escape);
            Check(!submitted && !dismissed, "preedit owns Enter and Escape before page and dialog shortcuts");
            presenter.PreeditText = null;
            Type(field, "实例 甲");
            KeyDown(field, Key.Enter);
            KeyDown(field, Key.Escape);
            Check(submitted && dismissed, "shortcuts work again after the composition commits");
            field.IsReadOnly = true;
            Type(field, "乙");
            Check(field.Text == "实例 甲", "read-only input ignores edits");

            var editor = Part<TextBox>(version, "PART_EditableTextBox");
            version.Focus(NavigationMethod.Tab);
            Check(editor.IsFocused && !editor.IsTabStop && line.Opacity == 0 &&
                !Part<Border>(editor, "FocusLine").IsVisible, "one editable combo tab stop and no duplicate underline");
            version.SelectedIndex = 1;
            Check(editor.Text == "1.21.1", "version selection populates the editable text");
            editor.SelectAll();
            Type(editor, "自定义版本");
            Check(version.Text == "自定义版本" && version.SelectedIndex == -1, "custom version survives clearing selection");

            var dot = Part<Ellipse>(slider, "ThumbDot");
            var rail = Part<Button>(slider, "PART_IncreaseButton");
            Check(dot.Transitions == null && slider.Focus(NavigationMethod.Tab), "immediate slider feedback and keyboard focus");
            KeyDown(slider, Key.Right);
            Check(slider.Value == 4, "one slider tick");
            Point Position(double fraction) => slider.TranslatePoint(
                new Point(10 + (slider.Bounds.Width - 20) * fraction, slider.Bounds.Height / 2), host)!.Value;
            rail.RaiseEvent(new PointerPressedEventArgs(rail, pointer, host, Position(.75), 1,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
                KeyModifiers.None, 1));
            Check(slider.Value == 15 && dot.RenderTransform?.Value.M11 < .9, "move-to-point presses the thumb");
            rail.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, rail, pointer, host, Position(.5), 2,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
            rail.RaiseEvent(new PointerReleasedEventArgs(rail, pointer, host, Position(.5), 3,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
                KeyModifiers.None, MouseButton.Left));
            Check(slider.Value == 10 && dot.RenderTransform?.Value.M11 >= 1, "rail drag continues and releases");

            host.Classes.Add("reducedMotion");
            var popup = Part<Popup>(choice, "PART_Popup");
            var arrow = (RotateTransform)Part<GlassComboChevron>(choice, "Chevron").RenderTransform!;
            var tint = Part<Border>(choice, "ComboTint");
            var shadow = (GlassComboPopup)popup.Child!;
            var surface = (Border)shadow.Child!;
            var options = (ScrollViewer)surface.Child!;
            choice.Focus(NavigationMethod.Tab);
            KeyDown(choice, Key.Space);
            await Until(() => popup.IsOpen && options.ScrollBarMaximum.Y > 100, "open native options from keyboard");
            Check(arrow.Angle == 180 && arrow.Transitions == null && tint.Opacity == .1,
                "reduced motion shows the open arrow and tint immediately");
            Check(surface.Opacity == 1 && surface.RenderTransform == null && surface.MaxHeight == 300 &&
                surface.Bounds.Width + 1 >= choice.Bounds.Width, "popup size and instant opening");
            host.Width = 300;
            await Until(() => host.ClientSize.Width < 330 && shadow.Bounds.Width <= host.ClientSize.Width + 1,
                "constrain long options after window resize");
            var before = page.Offset;
            var start = options.Offset.Y;
            Wheel(options);
            Check(Math.Abs(options.Offset.Y - start - 72) < 1 && page.Offset == before && choice.IsDropDownOpen,
                "option wheel stays in the popup");
            KeyDown(choice, Key.Escape);
            Check(!popup.IsOpen && choice.SelectedIndex == 0, "Escape dismisses without selecting");
            choice.IsDropDownOpen = true;
            await Until(() => popup.IsOpen && shadow.IsLoaded, "reopen options");
            Wheel(choice);
            await Until(() => page.Offset.Y > before.Y && !choice.IsDropDownOpen, "page wheel moves and dismisses popup");

            host.Classes.Remove("reducedMotion");
            choice.IsDropDownOpen = true;
            var turn = arrow.Transitions?.SingleOrDefault() as DoubleTransition;
            Check(turn is { Easing: CubicEaseOut } && turn.Duration == TimeSpan.FromMilliseconds(220) &&
                tint.Opacity == .1, "WPF open timing and immediate dropdown tint");
            await Until(() => arrow.Angle is > 0 and < 180, "observe an intermediate chevron angle");
            var beforeClose = arrow.Angle;
            choice.IsDropDownOpen = false;
            Check(ReferenceEquals(arrow.Transitions?.SingleOrDefault(), turn) &&
                turn!.Duration == TimeSpan.FromMilliseconds(200) && Math.Abs(arrow.Angle - beforeClose) < 1,
                "reverse from the current angle with WPF close timing");
            host.Classes.Add("reducedMotion");
            Check(arrow.Angle == 0 && arrow.Transitions == null, "reduced motion stops an active chevron turn");
            host.Classes.Remove("reducedMotion");
            choice.IsDropDownOpen = true;
            choice.IsEnabled = false;
            await Until(() => !popup.IsOpen && !shadow.IsAttachedToVisualTree(), "disable during popup entrance");
            Check(surface.Opacity == 1 && surface.RenderTransform == null && !choice.Focus(),
                "dismissal cancels animation and restores the reusable surface");
            ((StackPanel)page.Content!).Children.Remove(choice);
            Check(arrow.Transitions == null, "detaching the field stops the chevron");
            Console.WriteLine("PASS input, editable combo, keyboard, popup resize/wheel/dismissal and rail drag");
        }
        finally
        {
            host.Close();
            if (window.IsActive && savedFocus is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true })
                savedFocus.Focus();
        }
    }
}
