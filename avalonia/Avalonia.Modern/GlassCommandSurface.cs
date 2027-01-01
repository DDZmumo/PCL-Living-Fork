// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace PCLLF.Modern;

// PressFeedback belongs to the template, never the button's own transform:
// the latter can already be in use by the rail, carousel or page entrance.
public sealed class GlassCommandSurface : GlassPressSurface
{
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TemplatedParent is Button button && !button.Classes.Contains("bandContent")) BindPress(button, this);
    }
}

// WPF PressFeedback and ToggleFeedback both track the pointer independently
// of Button.IsPressed, which can also be set by Space while the mouse hovers.
public abstract class GlassPressSurface : Grid
{
    public static readonly StyledProperty<bool> ReduceMotionProperty =
        AvaloniaProperty.Register<GlassPressSurface, bool>(nameof(ReduceMotion));

    public bool ReduceMotion
    {
        get => GetValue(ReduceMotionProperty);
        set => SetValue(ReduceMotionProperty, value);
    }

    private Motion? press;
    private Button? owner;
    private Control? target;
    private IPointer? pointer;
    private bool pressing;

    protected bool Snap => ReduceMotion || !IsEffectivelyVisible || owner is not { IsLoaded: true } ||
        TopLevel.GetTopLevel(this)?.DataContext is Workbench { Data.Motion: false } or Workbench { Data.VisualMode: 2 };

    protected void BindPress(Button button, Control part)
    {
        owner = button;
        target = part;
        button.PropertyChanged += Changed;
        button.AddHandler(PointerPressedEvent, Pressed, RoutingStrategies.Tunnel, true);
        button.AddHandler(PointerReleasedEvent, Released, RoutingStrategies.Tunnel, true);
        button.PointerCaptureLost += CaptureLost;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (owner != null)
        {
            owner.PropertyChanged -= Changed;
            owner.RemoveHandler(PointerPressedEvent, Pressed);
            owner.RemoveHandler(PointerReleasedEvent, Released);
            owner.PointerCaptureLost -= CaptureLost;
        }
        press?.To(0, true);
        pressing = false;
        pointer = null;
        press = null;
        target = owner = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ReduceMotionProperty && ReduceMotion)
            press?.To(pressing ? 1 : 0, true);
    }

    private void Pressed(object? sender, PointerPressedEventArgs e)
    {
        if (owner?.IsEffectivelyEnabled != true || e.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            pointer != null) return;
        pointer = e.Pointer;
        SetPressed(true);
    }

    private void Released(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer == pointer && e.InitialPressMouseButton == MouseButton.Left) Release();
    }

    private void CaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (e.Pointer == pointer) Release();
    }

    private void Release()
    {
        pointer = null;
        SetPressed(false);
    }

    private void Changed(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (owner == null || pointer == null) return;
        if (!owner.IsEffectivelyEnabled || !owner.IsEffectivelyVisible) Release();
        else if (e.Property == IsPointerOverProperty)
            SetPressed(owner.IsPointerOver && pointer.Captured != null && owner.IsPressed);
    }

    private void SetPressed(bool down)
    {
        if (target == null || down == pressing) return;
        pressing = down;
        if (press == null)
        {
            var scale = new ScaleTransform(1, 1);
            target.RenderTransform = scale;
            press = new Motion(this, 0, .16, 1, p => scale.ScaleX = scale.ScaleY = 1 - .02 * p);
        }
        press.To(down ? 1 : 0, Snap);
    }
}
