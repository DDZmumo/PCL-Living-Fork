// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;

namespace PCLLF.Modern;

// Keep one transition per chevron. Swapping the entire Transitions collection
// on :dropdownopen disposes the in-flight rotation before it can reverse.
public sealed class GlassComboChevron : Avalonia.Controls.Shapes.Path
{
    public static readonly StyledProperty<bool> OpenProperty =
        AvaloniaProperty.Register<GlassComboChevron, bool>(nameof(Open));
    public static readonly StyledProperty<bool> ReduceMotionProperty =
        AvaloniaProperty.Register<GlassComboChevron, bool>(nameof(ReduceMotion));

    public bool Open
    {
        get => GetValue(OpenProperty);
        set => SetValue(OpenProperty, value);
    }

    public bool ReduceMotion
    {
        get => GetValue(ReduceMotionProperty);
        set => SetValue(ReduceMotionProperty, value);
    }

    private readonly RotateTransform rotation = new();
    private readonly DoubleTransition turn = new()
    {
        Property = RotateTransform.AngleProperty, Easing = new CubicEaseOut()
    };

    public GlassComboChevron() => RenderTransform = rotation;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != OpenProperty && change.Property != ReduceMotionProperty) return;
        if (ReduceMotion || !IsLoaded || !IsEffectivelyVisible ||
            TopLevel.GetTopLevel(this)?.DataContext is Workbench { Data.Motion: false } or Workbench { Data.VisualMode: 2 })
            rotation.Transitions = null;
        else
        {
            turn.Duration = TimeSpan.FromMilliseconds(Open ? 220 : 200);
            rotation.Transitions ??= new Transitions { turn };
        }
        rotation.Angle = Open ? 180 : 0;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        rotation.Transitions = null;
        base.OnDetachedFromVisualTree(e);
    }
}
