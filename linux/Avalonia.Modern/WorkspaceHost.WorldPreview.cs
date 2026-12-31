// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using PCLLF.Desktop.Backend;
using PCLLF.WorldPreview.Core;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private Task ShowWorldAsync(string folder) =>
        ShowPreview("世界地图", token => WorldPreviewSession.OpenSave(folder, token));

    private Task ShowSchematicAsync(string file) =>
        ShowPreview("投影预览", token => WorldPreviewSession.OpenSchematic(file, token));

    private Task ShowSeedAsync() => ShowPreview("种子地图", null);

    private Task ShowPreview(string title, Func<CancellationToken, WorldPreviewSession>? open) =>
        TopLevel.GetTopLevel(this) is Window owner
            ? new WorldViewer(this, owner, title, Token).ShowAsync(open, version: vm.Selected?.Version)
            : Task.CompletedTask;

    private sealed partial class WorldViewer
    {
        private static readonly WorldDimension[] Dimensions = [WorldDimension.Overworld, WorldDimension.Nether, WorldDimension.End];
        private readonly WorkspaceHost host;
        private readonly Window owner, dialog;
        private readonly CancellationTokenSource lifetime;
        private readonly CancellationToken token;
        private readonly TextBlock title = SingleLine("", 17, true), description = SingleLine("", 12);
        private readonly TextBlock detail = SingleLine("", 12), position = SingleLine("", 12, true);
        private readonly TextBlock message = Text("");
        private readonly Border notice, sidePanel = new() { IsVisible = false };
        private readonly Grid viewport;
        private readonly Image image = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
        private readonly TranslateTransform drag = new();
        private readonly Motion panelMotion;
        private bool sideOpen;
        private readonly WrapPanel commands = new() { ItemSpacing = 6, LineSpacing = 6 };
        private readonly StackPanel seedBar = Stack();
        private readonly Button cancel, retry;
        private readonly ProgressBar busy = new() { IsIndeterminate = true, Height = 3, IsVisible = false };
        private WorldPreviewSession? session;
        private WorldView view;
        private Action? syncControls;
        private CancellationTokenSource? request;
        private Func<CancellationToken, WorldPreviewSession>? retryOpen;
        private Task work = Task.CompletedTask;
        private bool loading, retrySurvey;

        public WorldViewer(WorkspaceHost host, Window owner, string caption, CancellationToken parent)
        {
            this.host = host;
            this.owner = owner;
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(parent);
            token = lifetime.Token;
            dialog = new Window
            {
                Title = caption, FontFamily = owner.FontFamily, Foreground = owner.Foreground,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = Math.Clamp(owner.Bounds.Width - 32, 760, 1100), Height = Math.Clamp(owner.Bounds.Height - 36, 520, 760),
                MinWidth = 590, MinHeight = 455
            };
            dialog.Bind(Window.BackgroundProperty, new DynamicResourceExtension("Sheet"));
            dialog.Classes.Set("reducedMotion", !host.ResourceMotion);
            title.Text = caption;
            description.Classes.Add("muted");
            var header = Stack(title, description);
            header.Spacing = 2;
            cancel = host.Btn("取消", () => request?.Cancel());
            retry = host.Btn("重试", () => Schedule(retryOpen, survey: retrySurvey));
            retry.IsVisible = cancel.IsVisible = false;
            var close = host.Btn("关闭", () => dialog.Close());
            var toolbar = Stack(Pair(header, Row(cancel, retry, close)), seedBar, commands);
            seedBar.IsVisible = false;

            image.RenderTransform = drag;
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.None);
            var target = new Border
            {
                Width = 11, Height = 11, CornerRadius = new(6), BorderThickness = new(2), BorderBrush = Brushes.White,
                Background = Brush.Parse("#9C273958"), HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
            };
            notice = Surface(message, "Sheet", 10);
            notice.IsHitTestVisible = false;
            notice.Padding = new Thickness(16, 10);
            notice.Margin = new Thickness(24);
            notice.MaxWidth = 450;
            notice.HorizontalAlignment = HorizontalAlignment.Center;
            notice.VerticalAlignment = VerticalAlignment.Center;
            viewport = new Grid
            {
                Background = Brush.Parse("#1A2738"), ClipToBounds = true, Focusable = true,
                Children = { image, target, notice, busy }
            };
            busy.VerticalAlignment = VerticalAlignment.Top;
            AutomationProperties.SetName(viewport, caption + "，方向键平移，滚轮缩放，Home 复位");
            var stage = Surface(viewport, "Field", 12);
            stage.ClipToBounds = true;
            sidePanel.Width = 192;
            sidePanel.Padding = new Thickness(10, 8);
            sidePanel.CornerRadius = new CornerRadius(12);
            sidePanel.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Picked"));
            var shift = new TranslateTransform();
            sidePanel.RenderTransform = shift;
            panelMotion = new Motion(sidePanel, 0, .22, 1, t =>
            {
                sidePanel.Opacity = Motion.Unit(t);
                shift.X = 8 * (1 - t);
                if (!sideOpen && t <= 0) sidePanel.IsVisible = false;
            });
            panelMotion.To(0, true);
            var middle = Pair(stage, sidePanel);
            var footer = Pair(detail, position);
            Grid.SetRow(middle, 1);
            Grid.SetRow(footer, 2);
            var layout = new Grid
            {
                Margin = new Thickness(18, 12, 18, 14), RowDefinitions = new("Auto,*,Auto"), RowSpacing = 10,
                Children = { toolbar, middle, footer }
            };
            dialog.Content = layout;
            dialog.Opened += (_, _) => host.ResourceEnter(layout);
            dialog.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape) return;
                e.Handled = true;
                dialog.Close();
            };
            dialog.Closed += (_, _) => lifetime.Cancel();
            BindViewport();
        }

        public async Task ShowAsync(Func<CancellationToken, WorldPreviewSession>? open, long seed = 0, string? version = null)
        {
            using var registration = token.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (dialog.IsVisible) dialog.Close();
            }));
            try
            {
                token.ThrowIfCancellationRequested();
                var closed = dialog.ShowDialog(owner);
                if (open == null) SeedControls(seed, version);
                else Schedule(open);
                await closed;
            }
            finally
            {
                lifetime.Cancel();
                await work;
                ClearImage();
                if (session != null) await Task.Run(session.Dispose);
                lifetime.Dispose();
            }
        }

        private void SeedControls(long initial, string? version)
        {
            var seed = Edit("数字或文本种子", initial.ToString(CultureInfo.InvariantCulture));
            seed.MaxLength = 256;
            var versions = Combo(SeedWorldSource.Versions, SeedWorldSource.ResolveVersion(version));
            bool terrain = WorldPreviewSession.CanPredictTerrain;
            versions.IsVisible = terrain;
            versions.Width = 112;
            var slime = new CheckBox { Content = "史莱姆区块", IsChecked = !terrain, IsVisible = terrain };
            slime.IsCheckedChanged += (_, _) => versions.IsEnabled = slime.IsChecked != true;
            void Generate()
            {
                string value = seed.Text ?? "", selected = versions.SelectedItem as string ?? "";
                bool chunks = slime.IsChecked == true;
                Schedule(t => WorldPreviewSession.OpenSeed(value, selected, chunks, t));
            }
            host.Enter(seed, () => { Generate(); return Task.CompletedTask; });
            seedBar.Children.Add(Pair(seed, Row(versions, slime, host.Btn("生成地图", Generate, true))));
            if (!terrain) seedBar.Children.Add(Hint("此平台支持 Java 版史莱姆区块计算。生物群系与地形预测需要 Windows x64。"));
            seedBar.IsVisible = true;
            Generate();
        }

        private void ShowMessage(string text)
        {
            bool appearing = !notice.IsVisible && text.Length > 0;
            notice.IsVisible = text.Length > 0;
            message.Text = text;
            if (appearing) host.ResourceEnter(notice);
        }

        private void ShowSidePanel(bool visible, bool snap = false)
        {
            if (sideOpen == visible && !snap) return;
            // Keep the viewport size stable during the transition. Animating the column
            // width would schedule a fresh CPU map render for every intermediate width.
            sideOpen = sidePanel.IsHitTestVisible = sidePanel.IsEnabled = visible;
            if (visible) sidePanel.IsVisible = true;
            panelMotion.To(visible ? 1 : 0, snap || !host.ResourceMotion);
        }

        private void ClearImage()
        {
            var previous = image.Source;
            image.Source = null;
            (previous as IDisposable)?.Dispose();
        }

        private void Present(WorldFrame frame)
        {
            var pinned = GCHandle.Alloc(frame.Pixels, GCHandleType.Pinned);
            Bitmap result;
            try
            {
                result = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, pinned.AddrOfPinnedObject(),
                    new PixelSize(frame.Width, frame.Height), new Vector(96, 96), frame.Width * 4);
            }
            finally { pinned.Free(); }
            bool firstFrame = image.Source == null;
            ClearImage();
            image.Source = result;
            if (firstFrame && host.ResourceMotion)
            {
                // Leave the pan transform and all subsequent interactive frames alone.
                image.Opacity = 0;
                new Motion(image, 0, .22, 1, t => image.Opacity = Motion.Unit(t)).To(1);
            }
            drag.X = drag.Y = 0;
            detail.Text = frame.Detail.Length > 0 ? frame.Detail : view.ThreeD ? "左键平移 · 右键旋转 · 滚轮缩放" : "拖动平移 · 滚轮缩放";
            ToolTip.SetTip(detail, frame.Detail);
            ShowMessage(frame.Empty ? "当前位置没有可见方块，请尝试复位、切换维度或调整高度。" : "");
        }

        // Drain the previous request before reusing a source or releasing native handles.
        // Resize and wheel bursts cancel during the debounce and never build a queue of CPU renders.
        private void Schedule(Func<CancellationToken, WorldPreviewSession>? open = null, bool debounce = false, bool survey = false)
        {
            if (token.IsCancellationRequested || open == null && (session == null || loading)) return;
            request?.Cancel();
            request = CancellationTokenSource.CreateLinkedTokenSource(token);
            retryOpen = open;
            retrySurvey = survey;
            retry.IsVisible = false;
            loading = open != null;
            commands.IsEnabled = !loading;
            busy.IsVisible = cancel.IsVisible = true;
            if (loading) ShowMessage("正在读取预览数据…");
            else { syncControls?.Invoke(); ShowMessage(""); }
            work = RunAsync(work, request, open, debounce, survey);
        }

        private async Task RunAsync(Task previous, CancellationTokenSource current,
            Func<CancellationToken, WorldPreviewSession>? open, bool debounce, bool survey)
        {
            var ct = current.Token;
            try
            {
                await previous;
                if (debounce) await Task.Delay(80, ct);
                ct.ThrowIfCancellationRequested();
                if (open != null)
                {
                    var next = await Task.Run(() => open(ct), ct);
                    if (ct.IsCancellationRequested) { await Task.Run(next.Dispose); ct.ThrowIfCancellationRequested(); }
                    var old = session;
                    try
                    {
                        session = next;
                        ClearImage();
                        title.Text = next.Title;
                        description.Text = next.Description;
                        ToolTip.SetTip(title, next.Title);
                        ToolTip.SetTip(description, next.Description);
                        ResetView();
                        BuildCommands(next, open);
                        loading = false;
                        commands.IsEnabled = true;
                        syncControls?.Invoke();
                        ShowMessage("正在绘制…");
                    }
                    finally { if (old != null) await Task.Run(old.Dispose); }
                    ct.ThrowIfCancellationRequested();
                }
                var source = session!;
                var camera = view;
                if (survey)
                {
                    ShowMessage("正在查找附近的群系和结构…");
                    var found = await Task.Run(() => source.SurveyAsync(camera, ct), ct);
                    ct.ThrowIfCancellationRequested();
                    ShowSurvey(found, camera);
                    ShowMessage("");
                    return;
                }
                var frame = await Task.Run(() => source.RenderAsync(camera, ct), ct);
                ct.ThrowIfCancellationRequested();
                Present(frame);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                if (!token.IsCancellationRequested && request == current)
                {
                    retry.IsVisible = true;
                    ShowMessage("已取消预览。");
                }
            }
            catch (Exception error)
            {
                if (!ct.IsCancellationRequested)
                {
                    retry.IsVisible = true;
                    ShowMessage(error.GetBaseException().Message);
                }
            }
            finally
            {
                if (request == current)
                {
                    request = null;
                    loading = false;
                    commands.IsEnabled = true;
                    busy.IsVisible = cancel.IsVisible = false;
                }
                current.Dispose();
            }
        }
    }
}
