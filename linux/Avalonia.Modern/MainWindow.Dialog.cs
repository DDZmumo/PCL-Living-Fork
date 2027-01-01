// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLCS;

namespace PCLLF.Modern;

public sealed partial class MainWindow
{
    private Action? dismissDialog;

    // Ordinary confirmations share the shell's layout, focus and lifetime. Creating
    // another native window would reactivate and refresh the Mod page mid-command.
    internal Task<bool> ShowMessageAsync(string title, string message, bool canCancel) =>
        ShowPanelAsync(title, WorkspaceHost.MessageText(message), "确定", canCancel);

    internal Task<bool> ShowPanelAsync(string title, Control body, string accept, bool canCancel = true,
        double preferredWidth = 570, Control? focus = null, CancellationToken cancellation = default, bool stretch = false,
        Button? extra = null, string cancelLabel = "取消")
    {
        if (!IsVisible || closing || dismissDialog != null || cancellation.IsCancellationRequested) return Task.FromResult(false);
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var previous = FocusManager?.GetFocusedElement() as Control;
        var confirm = new Button { Content = LauncherText.Get(accept) };
        var cancel = new Button { Content = LauncherText.Get(cancelLabel) };
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        if (extra != null) actions.Children.Add(extra);
        actions.Children.Add(confirm);
        if (canCancel)
        {
            confirm.Classes.Add("primary");
            actions.Children.Add(cancel);
        }
        var card = WorkspaceHost.MessageCard(LauncherText.Get(title), body, actions, stretch);
        card.MaxWidth = preferredWidth;
        card.Margin = new Thickness(24, 20);
        card.VerticalAlignment = stretch ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        card.HorizontalAlignment = HorizontalAlignment.Stretch;
        var priorEffect = WindowBody.Effect;
        var bodyEnabled = WindowBody.IsEnabled;
        var toolsEnabled = WindowTools.IsEnabled;
        CancellationTokenRegistration registration = default;
        bool reduced = Classes.Contains("reducedMotion") || DataContext is Workbench { Data.Motion: false };
        var pose = new Pose(card);
        bool? closingResult = null;
        var motion = new Motion(card, 0, .44, .76, value =>
        {
            pose.Apply(value, 20 * (1 - value), .96 + .04 * value);
            if (value == 0 && closingResult.HasValue) Finish();
        });
        void Finish()
        {
            if (result.Task.IsCompleted) return;
            registration.Dispose();
            DialogLayer.IsVisible = false;
            DialogLayer.Children.Remove(card);
            WindowBody.Effect = priorEffect;
            WindowBody.IsEnabled = bodyEnabled;
            WindowTools.IsEnabled = toolsEnabled;
            dismissDialog = null;
            bool RestoreFocus() => IsActive && dismissDialog == null &&
                previous is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } &&
                previous.IsAttachedToVisualTree() && previous.Focus();
            bool restored = RestoreFocus();
            result.TrySetResult(closingResult == true && !cancellation.IsCancellationRequested);
            if (!restored && previous != null)
            {
                // Async command buttons remain disabled until their await resumes.
                Dispatcher.UIThread.Post(() =>
                {
                    if (FocusManager?.GetFocusedElement() == null) RestoreFocus();
                }, DispatcherPriority.Background);
            }
        }
        void CloseDialog(bool value)
        {
            if (closingResult.HasValue) return;
            closingResult = value;
            card.IsHitTestVisible = false;
            motion.To(0, reduced || !IsVisible || WindowState == WindowState.Minimized);
            // Minimized and occluded windows may stop requesting frames.
            if (!result.Task.IsCompleted) DispatcherTimer.RunOnce(Finish, TimeSpan.FromMilliseconds(500));
        }
        dismissDialog = () => CloseDialog(false);
        confirm.Click += (_, _) => CloseDialog(true);
        cancel.Click += (_, _) => CloseDialog(false);
        if (focus is TextBox { AcceptsReturn: false } field)
        {
            field.KeyDown += (_, e) =>
            {
                if (e.Handled || e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
                e.Handled = true;
                CloseDialog(true);
            };
        }
        registration = cancellation.Register(() => Dispatcher.UIThread.Post(() => CloseDialog(false)));
        GlassToolTips.Dismiss(this);
        WindowBody.IsEnabled = WindowTools.IsEnabled = false;
        if (!reduced) WindowBody.Effect = new BlurEffect { Radius = 8 };
        void FocusDialog()
        {
            if (closingResult.HasValue || !IsActive || cancellation.IsCancellationRequested) return;
            if ((focus ?? confirm).Focus() && focus is TextBox editor) editor.SelectAll();
        }
        card.Loaded += (_, _) => FocusDialog();
        DialogLayer.Children.Add(card);
        DialogLayer.IsVisible = true;
        motion.To(0, true);
        motion.To(1, reduced);
        if (focus == null) confirm.Focus();
        return result.Task;
    }
}
