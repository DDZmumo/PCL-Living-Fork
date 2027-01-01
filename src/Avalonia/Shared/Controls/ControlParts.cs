// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;

namespace PCLLF.UI.Shared;

/// <summary>Shell-neutral controls. Hosts provide localized text, palette resources and error handling.</summary>
public static class ControlParts
{
    public static Border Surface(Control content, string shade = "Field", int radius = 8, bool edge = true)
    {
        var border = new Border { Child = content, CornerRadius = new(radius), BorderThickness = new(edge ? 1 : 0) };
        border.Bind(Border.BackgroundProperty, new DynamicResourceExtension(shade));
        border.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("LineBrush"));
        return border;
    }

    public static TextBox Input(string placeholder, string? value = null) =>
        new() { PlaceholderText = placeholder, Text = value, VerticalContentAlignment = VerticalAlignment.Center };

    public static Button Command(string label, Func<Task> run, bool primary = false)
    {
        var button = new Button { Content = label, Classes = { "slim" }, VerticalAlignment = VerticalAlignment.Center };
        if (primary) button.Classes.Add("primary");
        bool running = false;
        button.Click += async (_, _) =>
        {
            if (running || !button.IsEffectivelyEnabled) return;
            running = true;
            try
            {
                var task = run();
                // A page can disable the command while it runs (for example,
                // reaching page one). Remove only our temporary busy override.
                using var busy = task.IsCompleted ? null :
                    button.SetValue(Button.IsEnabledProperty, false, BindingPriority.Animation);
                await task;
            }
            finally { running = false; }
        };
        return button;
    }
}
