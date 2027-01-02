// SPDX-License-Identifier: MPL-2.0
// Adapted from src/WPF/Modern/Main/Glass/GlassHelpPage.cs and the shared GlassPresentationExpander.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.LogPages;

namespace PCLLF.Modern;

internal abstract partial class WorkspacePage
{
    // Keep the same 36 DIP hit area, 26 DIP badge and deferred body in Help and About.
    internal StackPanel Disclosure(string title, Func<Control> create, bool open = false, Action<bool>? changed = null,
        Control? caption = null, Control? extra = null, bool deferred = false, bool animate = true)
    {
        var token = Token;
        var arrow = Glyph("M1,1 L5,5 9,1");
        arrow.Width = 10;
        arrow.Height = 5.5;
        arrow.StrokeThickness = 1.6;
        arrow.HorizontalAlignment = HorizontalAlignment.Center;
        arrow.Margin = new Thickness(0, 1, 0, 0);
        var rotation = new RotateTransform(open ? 0 : -90);
        arrow.RenderTransform = rotation;
        var fill = Surface(new Border(), "Picked", 13, false);
        fill.Opacity = .55;
        var badge = new Grid { Width = 26, Height = 26, Children = { fill, arrow } };
        var turn = new Motion(arrow, rotation.Angle, .24, .72, value => rotation.Angle = value);
        var rule = Divider();
        rule.Margin = new Thickness(0, 8, 0, 8);
        var panel = new Border();
        var inner = Lines(0, rule, panel);
        inner.VerticalAlignment = VerticalAlignment.Top;
        var clip = new Border { Child = inner, ClipToBounds = true, IsVisible = open, IsHitTestVisible = open };
        var label = caption ?? Text(title, 14, true);
        label.Opacity = .92;
        Control Build()
        {
            try { return create(); }
            catch (Exception e) { return Note("无法读取此内容。" + e.Message); }
        }
        if (open) panel.Child = Build();
        int revision = 0;
        void ShowBody(int current)
        {
            if (token.IsCancellationRequested || current != revision || !open) return;
            panel.Child ??= Build();
            Reveal(clip, true, !animate);
            if (!animate) return;
            // Authored help cards often wrap their actual rows in another StackPanel.
            Control? content = panel.Child;
            while (content is StackPanel { Children.Count: 1 } single) content = single.Children[0];
            if (content is StackPanel rows && rows.Children.Count > 1)
                Cascade(rows.Children.Where(row => row is not Border { Child.Height: 1 }));
        }
        var header = Btn(title, () =>
        {
            if (token.IsCancellationRequested) return;
            int current = ++revision;
            open = !open;
            changed?.Invoke(open);
            turn.To(open ? 0 : -90, !animate || !Data.Motion || Data.VisualMode == 2);
            clip.IsHitTestVisible = open;
            if (!open) Reveal(clip, false, !animate);
            else if (deferred && panel.Child == null)
                Dispatcher.UIThread.Post(() => ShowBody(current), DispatcherPriority.Background);
            else ShowBody(current);
        });
        header.Classes.Clear();
        header.Classes.Add("row");
        header.MinHeight = 36;
        header.Padding = new Thickness(0, 4);
        header.Cursor = new Cursor(StandardCursorType.Hand);
        var line = Pair(label, extra == null ? badge : Row(extra, badge));
        line.ColumnSpacing = 12;
        header.Content = line;
        header.PropertyChanged += (_, e) =>
        {
            if (e.Property != InputElement.IsPointerOverProperty && e.Property != Button.IsPressedProperty) return;
            fill.Opacity = header.IsPressed ? .75 : header.IsPointerOver ? 1 : .55;
            label.Opacity = header.IsPointerOver ? 1 : .92;
        };
        AutomationProperties.SetName(header, title);
        return Lines(0, header, clip);
    }
}
