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
        ShowPanelAsync(title, WorkspacePage.MessageText(message), "确定", canCancel);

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
        var card = WorkspacePage.MessageCard(LauncherText.Get(title), body, actions, stretch);
        card.MaxWidth = preferredWidth;
        card.Margin = new Thickness(24, 20);
        card.VerticalAlignment = stretch ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        card.HorizontalAlignment = HorizontalAlignment.Stretch;
        var model = DataContext as Workbench;
        var scene = Wallpaper.Scene(model);
        var priorEffect = Stage.Effect;
        var priorBackground = DialogLayer.Background;
        var scrim = new Border
        {
            Background = Brushes.Black, CornerRadius = new CornerRadius(12), IsHitTestVisible = false,
            ZIndex = int.MaxValue, Classes = { "dialogScrim" }
        };
        GlassPanel? videoFrost = null;
        BlurEffect? blur = null;
        double progress = 0;
        void AlignCard(object? sender, EventArgs args)
        {
            if (Stage.Bounds.Width <= 0 || Stage.TranslatePoint(default, this) is not { } origin) return;
            // Keep the panel centered on the body, not the icon rail. On a narrow
            // display spend the outer gutter before compressing the form.
            double inset = Math.Clamp((Stage.Bounds.Width - Math.Min(preferredWidth, 570)) / 2, 4, 24);
            var margin = new Thickness(origin.X + inset, origin.Y + 20,
                Math.Max(0, ClientSize.Width - origin.X - Stage.Bounds.Width) + inset,
                Math.Max(0, ClientSize.Height - origin.Y - Stage.Bounds.Height) + 20);
            if (card.Margin != margin) card.Margin = margin;
        }
        void UpdateVeil()
        {
            scrim.Opacity = .18 * progress;
            if (blur != null) blur.Radius = 6 * progress;
            if (videoFrost != null) videoFrost.Opacity = .55 * progress;
        }
        void ApplyMaterial()
        {
            card.ApplyMaterial(model, scene);
            // GlassModalEffects keeps the rail sharp. Reuse the prepared video
            // frost instead of blurring a live page on every wallpaper frame.
            if (scene is { Mode: not 2, HasVideo: false })
            {
                blur ??= new BlurEffect();
                Stage.Effect = blur;
            }
            else if (blur != null)
            {
                Stage.Effect = priorEffect;
                blur = null;
            }
            if (scene is { Mode: not 2, HasVideo: true })
            {
                if (videoFrost == null)
                {
                    videoFrost = new GlassPanel
                    {
                        Untinted = true, Edge = false, IsHitTestVisible = false, ZIndex = int.MaxValue - 1
                    };
                    Stage.Children.Add(videoFrost);
                }
            }
            else if (videoFrost != null)
            {
                Stage.Children.Remove(videoFrost);
                videoFrost = null;
            }
            UpdateVeil();
        }
        var bodyEnabled = WindowBody.IsEnabled;
        var toolsEnabled = WindowTools.IsEnabled;
        CancellationTokenRegistration registration = default;
        bool reduced = Classes.Contains("reducedMotion") || model is not { Data.Motion: true, Data.VisualMode: not 2 };
        var pose = new Pose(card);
        bool? closingResult = null;
        var motion = new Motion(card, 0, .44, .76, value =>
        {
            pose.Apply(value, 20 * (1 - value), .96 + .04 * value);
            progress = Motion.Unit(value);
            UpdateVeil();
            card.SampleBackdrop();
            if (value == 0 && closingResult.HasValue) Finish();
        });
        void Finish()
        {
            if (result.Task.IsCompleted) return;
            registration.Dispose();
            Activated -= RestoreDialogFocus;
            PropertyChanged -= RetryDialogFocus;
            if (scene != null) scene.SettingsChanged -= ApplyMaterial;
            Stage.LayoutUpdated -= AlignCard;
            DialogLayer.IsVisible = false;
            DialogLayer.Children.Remove(card);
            DialogLayer.Background = priorBackground;
            Stage.Children.Remove(scrim);
            if (videoFrost != null) Stage.Children.Remove(videoFrost);
            if (blur != null) Stage.Effect = priorEffect;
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
        // The transparent input shield still spans the window. Only the main
        // body is dimmed, leaving the rail, outer gap and window tools untouched.
        DialogLayer.Background = Brushes.Transparent;
        Stage.Children.Add(scrim);
        Stage.LayoutUpdated += AlignCard;
        AlignCard(null, EventArgs.Empty);
        if (scene != null) scene.SettingsChanged += ApplyMaterial;
        ApplyMaterial();
        // The shell may be temporarily disabled or inactive while another
        // window is opening. Retry initial focus once it can accept input.
        void RestoreDialogFocus(object? sender, EventArgs args) => FocusDialog();
        void RetryDialogFocus(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == IsEnabledProperty && IsEnabled)
                Dispatcher.UIThread.Post(FocusDialog, DispatcherPriority.Loaded);
        }
        void FocusDialog()
        {
            if (closingResult.HasValue || !IsActive || !IsEnabled || cancellation.IsCancellationRequested) return;
            if (!(focus ?? confirm).Focus()) return;
            Activated -= RestoreDialogFocus;
            PropertyChanged -= RetryDialogFocus;
            if (focus is TextBox editor) editor.SelectAll();
        }
        Activated += RestoreDialogFocus;
        PropertyChanged += RetryDialogFocus;
        card.Loaded += (_, _) => FocusDialog();
        DialogLayer.Children.Add(card);
        DialogLayer.IsVisible = true;
        motion.To(0, true);
        motion.To(1, reduced);
        if (focus == null) confirm.Focus();
        return result.Task;
    }
}
