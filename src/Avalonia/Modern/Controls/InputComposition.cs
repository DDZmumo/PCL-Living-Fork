// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace PCLLF.Modern;

// An IME can leave a routed Enter or Escape behind while the text is still
// provisional. Intercept it before the launcher, a dialog or a form acts on it.
// Native text input and the final committed TextInput event are left alone.
internal static class InputComposition
{
    private static bool initialized;

    internal static void Initialize()
    {
        if (initialized) return;
        initialized = true;
        InputElement.KeyDownEvent.AddClassHandler<TopLevel>((_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape) || e.Source is not Visual source) return;
            var editor = source as TextBox ?? source.FindAncestorOfType<TextBox>();
            if (editor != null && editor.GetVisualDescendants().OfType<TextPresenter>()
                    .Any(text => !string.IsNullOrEmpty(text.PreeditText)))
                e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }
}
