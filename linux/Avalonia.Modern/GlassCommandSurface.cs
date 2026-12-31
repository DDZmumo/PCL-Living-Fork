// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace PCLLF.Modern;

// PressFeedback belongs to the template, never the button's own transform:
// the latter can already be in use by the rail, carousel or page entrance.
public sealed class GlassCommandSurface : Grid
{
    private Motion? press;
    private Button? owner;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TemplatedParent is not Button button) return;
        owner = button;
        button.PropertyChanged += Changed;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (owner != null) owner.PropertyChanged -= Changed;
        owner = null;
        press?.To(0, true);
        base.OnDetachedFromVisualTree(e);
    }

    private void Changed(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (owner is null || (e.Property != Button.IsPressedProperty &&
            e.Property != IsPointerOverProperty && e.Property != IsEffectivelyEnabledProperty)) return;
        bool down = owner.IsPressed && owner.IsPointerOver && owner.IsEffectivelyEnabled;
        if (press == null)
        {
            if (!down) return;
            var scale = new ScaleTransform(1, 1);
            RenderTransform = scale;
            press = new Motion(this, 0, .16, 1, p => scale.ScaleX = scale.ScaleY = 1 - .02 * p);
        }
        var root = TopLevel.GetTopLevel(this);
        press.To(down ? 1 : 0, !IsEffectivelyVisible || root?.Classes.Contains("reducedMotion") == true ||
            root?.DataContext is Workbench { Data.Motion: false });
    }
}
