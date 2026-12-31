// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Shape = Avalonia.Controls.Shapes.Shape;

namespace PCLLF.Modern;

// Only the Glass templates instantiate this grid. Buttons with a local template (including
// the account tiles) keep their own feedback, focus handling and transform.
public sealed class GlassChoiceSurface : Grid
{
    public static readonly StyledProperty<bool> ReduceMotionProperty =
        AvaloniaProperty.Register<GlassChoiceSurface, bool>(nameof(ReduceMotion));

    public bool ReduceMotion
    {
        get => GetValue(ReduceMotionProperty);
        set => SetValue(ReduceMotionProperty, value);
    }

    private ToggleButton? owner;
    private Control? active;
    private Shape? check, mixed;
    private TranslateTransform? travel;
    private ScaleTransform? core;
    private readonly ScaleTransform pressScale = new(1, 1);
    private readonly Motion press;
    private Motion? position;
    private bool keyboard, showMixed, pressing;

    public GlassChoiceSurface()
    {
        // MotionTokens.Press and PressedScale in the WPF shell.
        press = new Motion(this, 0, .16, 1, p => pressScale.ScaleX = pressScale.ScaleY = 1 - .02 * p);
    }

    private bool Snap => ReduceMotion || !IsEffectivelyVisible || owner is not { IsLoaded: true } ||
        TopLevel.GetTopLevel(this)?.DataContext is Workbench { Data.Motion: false };

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TemplatedParent is not ToggleButton toggle) return;
        // Ring choices only use the static WPF hover and selection triggers.
        if (toggle is RadioButton && toggle.Classes.Contains("radioBox")) return;
        owner = toggle;
        if (toggle is RadioButton)
        {
            RenderTransform = pressScale;
        }
        else
        {
            // Both templates put the indicator first. Never walk the content presenter:
            // it can contain a large preview or even another toggle with the same part names.
            var indicator = Children[0];
            if (toggle is CheckBox) indicator.RenderTransform = pressScale;
            foreach (var part in indicator.GetVisualDescendants().OfType<Control>())
            {
                switch (part.Name)
                {
                    case "TrackActive": active = part; break;
                    case "SwitchThumb": part.RenderTransform = pressScale; break;
                    case "ThumbTravel": part.RenderTransform = travel = new TranslateTransform(); break;
                    case "CheckCore": part.RenderTransform = core = new ScaleTransform(); break;
                    case "CheckMark": check = (Shape)part; break;
                    case "CheckMixed": mixed = (Shape)part; break;
                }
            }
            position = new Motion(this, 0, .22, 1, PaintSelection);
            Select(true);
        }
        toggle.PropertyChanged += Changed;
        toggle.AddHandler(KeyDownEvent, KeyPressed, RoutingStrategies.Tunnel, true);
        toggle.AddHandler(KeyUpEvent, KeyReleased, RoutingStrategies.Bubble, true);
        toggle.AddHandler(PointerPressedEvent, PointerStarted, RoutingStrategies.Tunnel, true);
        Press(true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (owner is { } toggle)
        {
            toggle.PropertyChanged -= Changed;
            toggle.RemoveHandler(KeyDownEvent, KeyPressed);
            toggle.RemoveHandler(KeyUpEvent, KeyReleased);
            toggle.RemoveHandler(PointerPressedEvent, PointerStarted);
        }
        press.To(0, true);
        position?.To(0, true);
        owner = null;
        position = null;
        active = null;
        core = null;
        travel = null;
        check = mixed = null;
        keyboard = showMixed = pressing = false;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ReduceMotionProperty && ReduceMotion && owner != null)
        {
            Select(true);
            pressing = false;
            press.To(0, true);
        }
    }

    private void KeyPressed(object? sender, KeyEventArgs e)
    {
        if (e.Source == owner && e.Key is Key.Space or Key.Enter) keyboard = true;
    }

    private void KeyReleased(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Space or Key.Enter) keyboard = false;
    }

    private void PointerStarted(object? sender, PointerPressedEventArgs e) => keyboard = false;

    private void Changed(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ToggleButton.IsCheckedProperty) Select(keyboard || Snap);
        else if (e.Property == Button.IsPressedProperty || e.Property == IsPointerOverProperty ||
                 e.Property == IsEffectivelyEnabledProperty)
        {
            if (owner?.IsEffectivelyEnabled != true) keyboard = false;
            Press(Snap);
        }
        else if (e.Property == IsFocusedProperty && owner?.IsFocused != true) keyboard = false;
    }

    private void Press(bool snap)
    {
        bool down = !keyboard && owner is { IsEffectivelyEnabled: true, IsPressed: true, IsPointerOver: true };
        if (down == pressing) return;
        pressing = down;
        press.To(down ? 1 : 0, snap);
    }

    private void Select(bool snap)
    {
        if (position == null || owner == null) return;
        bool? value = owner.IsChecked;
        // Preserve the outgoing glyph while retracting. The mixed state is used by group selectors.
        if (value != false) showMixed = value == null && mixed != null;
        position.To(value == true || value == null && showMixed ? 1 : 0, snap);
    }

    private void PaintSelection(double progress)
    {
        // WPF ToggleFeedback drives every part from the same spring. In particular, a
        // reversal retracts the mark before it fades, instead of immediately erasing it.
        double p = Motion.Unit(progress);
        if (active != null) active.Opacity = p;
        if (travel != null) travel.X = 20 * progress;
        if (core != null) core.ScaleX = core.ScaleY = .52 + .48 * p;
        if (check != null)
        {
            check.Opacity = showMixed ? 0 : Motion.Unit(2.5 * p);
            check.StrokeDashOffset = 7.6 * (1 - p);
        }
        if (mixed != null) mixed.Opacity = showMixed ? Motion.Unit(2.5 * p) : 0;
    }
}
