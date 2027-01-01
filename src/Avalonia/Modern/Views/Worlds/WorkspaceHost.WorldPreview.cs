// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLLF.Desktop.Backend;
using PCLLF.WorldPreview.Core;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

public sealed partial class MainWindow
{
    internal static Func<IAcceleratedVoxelRenderer>? CreateVoxelRenderer { get; set; }
}

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    private WorldViewer? worldPreview;
    private Control[] previewList = [];
    private Control? previewFocus;
    private Vector previewOffset;
    private Action? previewScrollHome, previewFind;

    internal bool InWorldPreview => worldPreview != null;

    private Task ShowWorldAsync(string folder) =>
        ShowPreview("Save", "世界地图", token => WorldPreviewSession.OpenSave(folder, token));

    internal Task ShowSchematicAsync(string file)
    {
        var game = vm.Selected;
        return ShowPreview("Schematic", "投影预览", token => SchematicResources.Open(file, game, token));
    }

    internal void SeedExplorerPage() => _ = ShowPreview("Seed", "种子探索器", null);

    private Task ShowPreview(string kind, string title, Func<CancellationToken, WorldPreviewSession>? open,
        long seed = 0, string? version = null)
    {
        Token.ThrowIfCancellationRequested();
        bool standalone = vm.Page == Route.Worlds;
        var next = new WorldViewer(this, kind, title, Token, standalone);
        var previous = worldPreview;
        if (standalone)
        {
            // More -> Seed Explorer is itself a document, even without a selected game.
            viewer.IsVisible = false;
            scrollHome = null;
        }
        else if (previous == null)
        {
            // Keep the original scroll tree and its selection dock alive. Detaching
            // recycled rows would release their thumbnails and selection bindings.
            previewList = documentHost.Children.Where(c => c.IsVisible).ToArray();
            previewFocus = viewer.IsKeyboardFocusWithin
                ? TopLevel.GetTopLevel(deck)?.FocusManager?.GetFocusedElement() as Control : null;
            previewOffset = viewer.Offset;
            previewScrollHome = scrollHome;
            previewFind = findVersion;
            scrollHome = findVersion = null;
            if (backToTop != null) backToTop.IsVisible = false;
            foreach (var control in previewList) control.IsVisible = false;
        }
        worldPreview = next;
        documentHost.Children.Add(next.Root);
        try
        {
            next.Start(open, seed, version ?? vm.Selected?.Version);
            if (!standalone) Pages.Resources.ResourceEnter(next.Root);
        }
        catch
        {
            if (standalone) { ResetWorldPreview(); viewer.IsVisible = true; }
            else if (previous == null) BackFromWorldPreview();
            else { worldPreview = previous; ReleasePreview(next); }
            throw;
        }
        // A successful save -> explorer handoff replaces the save, as in
        // PreviewSelection.TryExplore. Back still restores the original list.
        if (previous != null) ReleasePreview(previous);
        return Task.CompletedTask;
    }

    private void ReleasePreview(WorldViewer preview)
    {
        documentHost.Children.Remove(preview.Root);
        _ = Guard(preview.CloseAsync);
    }

    internal void ResetWorldPreview()
    {
        if (worldPreview is not { } current) return;
        worldPreview = null;
        ReleasePreview(current);
        previewList = [];
        previewFocus = null;
        previewScrollHome = previewFind = null;
    }

    internal bool BackFromWorldPreview()
    {
        if (worldPreview == null) return false;
        if (worldPreview.DismissPanel()) return true;
        if (previewList.Length == 0) return false;
        foreach (var control in previewList)
            if (control == viewer || control.IsEnabled) control.IsVisible = true;
        scrollHome = previewScrollHome;
        findVersion = previewFind;
        var focus = previewFocus;
        ResetWorldPreview();
        if (focus is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } && focus.IsAttachedToVisualTree() &&
            TopLevel.GetTopLevel(deck) is MainWindow { IsActive: true }) focus.Focus();
        viewer.Offset = previewOffset;
        if (backToTop != null) backToTop.IsVisible = viewer.Offset.Y > 160;
        Pages.Resources.ResourceEnter(viewer, returning: true);
        return true;
    }

    private sealed partial class WorldViewer
    {
        private static readonly WorldDimension[] Dimensions = [WorldDimension.Overworld, WorldDimension.Nether, WorldDimension.End];
        private readonly WorkspaceLayout host;
        public Grid Root { get; }
        private readonly CancellationTokenRegistration canceled;
        private readonly CancellationTokenSource lifetime;
        private readonly CancellationToken token;
        private readonly TextBlock title = SingleLine("", 17, true), description = SingleLine("", 12);
        private readonly TextBlock detail = SingleLine("", 12);
        private readonly TextBlock message = Text("");
        private readonly Border notice, sidePanel, locator;
        private readonly MapPlate commandPlate, footer;
        private readonly Grid viewport, middle, stage;
        private readonly GlassPanel strip;
        public bool DismissPanel() => session is { IsSchematic: true }
            ? TryDismissSchematicStatistics() : DismissWorldDrawer();
        private readonly Image image = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
        private readonly TranslateTransform drag = new();
        private readonly Motion panelMotion;
        private bool sideOpen, docked;
        private Button? materialsButton, panelClose;
        private readonly WrapPanel commands = new();
        private readonly WrapPanel headerActions = new() { ItemSpacing = 7, LineSpacing = 4 };
        private readonly WrapPanel seedBar = new() { ItemSpacing = 8, LineSpacing = 5 };
        private readonly Button cancel, retry;
        private readonly ProgressBar busy = new() { IsIndeterminate = true, Height = 3, IsVisible = false };
        private WorldPreviewSession? session;
        private WorldView view;
        private Action? syncControls;
        private CancellationTokenSource? request;
        private Func<CancellationToken, WorldPreviewSession>? retryOpen;
        private Task work = Task.CompletedTask;
        private bool loading, retrySurvey;
        private PCLCS.LauncherActivity? activity;
        private bool paused, deferred;
        private string titleTip = "", rendererTip = "";

        private static T Identify<T>(T control, string name) where T : Control
        {
            AutomationProperties.SetAutomationId(control, "WorldPreview." + name);
            return control;
        }

        public WorldViewer(WorkspaceLayout host, string kind, string caption, CancellationToken parent, bool standalone)
        {
            this.host = host;
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(parent);
            token = lifetime.Token;
            Identify(title, "Title").Text = PCLCS.LauncherText.Get(caption);
            title.FontSize = kind == "Schematic" ? 20 : 18;
            description.Classes.Add("muted");
            title.MaxWidth = kind == "Schematic" ? double.PositiveInfinity : 175;
            var captionBlock = kind == "Schematic" ? Stack(title, description) : Row(title, description);
            captionBlock.Spacing = 8;
            description.IsVisible = kind == "Save";
            Control header = captionBlock;
            if (!standalone)
            {
                var back = Identify(host.Symbol("M15,4 L7,12 L15,20",
                    kind == "Schematic" ? "返回投影列表" : "返回存档列表", () => host.BackFromWorldPreview()), "Back");
                back.Width = back.Height = 36;
                back.CornerRadius = new CornerRadius(18);
                header = kind == "Schematic" ? Leading(back, captionBlock, 12) : Row(back, captionBlock);
                if (header is StackPanel row) row.Spacing = 10;
            }
            cancel = Identify(host.Symbol("M6,6 L18,18 M6,18 L18,6", "取消", () => request?.Cancel()), "Cancel");
            retry = Identify(host.Symbol("M20,4 V10 H14 M19.5,10 A7,7 0 1 0 20,15", "重试",
                () => Schedule(retryOpen, survey: retrySurvey)), "Retry");
            cancel.Width = cancel.Height = retry.Width = retry.Height = 32;
            retry.IsVisible = cancel.IsVisible = false;
            Control toolbar;
            if (kind != "Schematic")
            {
                // Keep the same space while drawing. Wrapping a transient cancel
                // button onto another row would resize and restart the renderer.
                title.MaxWidth = 175;
                header.VerticalAlignment = VerticalAlignment.Center;
                seedBar.Children.Add(header);
                if (kind == "Save") seedBar.Children.Add(headerActions);
                toolbar = Pair(seedBar, new Grid { Width = 32, Children = { cancel, retry } });
            }
            else toolbar = Pair(header, Row(headerActions, cancel, retry));
            strip = new GlassPanel { Child = toolbar, CornerRadius = new(14), Padding = new Thickness(12, 8) };

            Identify(image, "Image");
            Identify(message, "Message");
            image.RenderTransform = drag;
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.None);
            notice = Surface(message, "Sheet", 10);
            notice.IsHitTestVisible = false;
            notice.Padding = new Thickness(16, 10);
            notice.Margin = new Thickness(24);
            notice.MaxWidth = 450;
            notice.HorizontalAlignment = HorizontalAlignment.Center;
            notice.VerticalAlignment = VerticalAlignment.Center;
            viewport = new Grid
            {
                Background = Brushes.Transparent, ClipToBounds = true, Focusable = true,
                Children = { image, notice, busy }
            };
            Identify(viewport, "Viewport");
            busy.VerticalAlignment = VerticalAlignment.Top;
            AutomationProperties.SetName(viewport, caption + "，方向键平移，滚轮缩放，Home 复位");
            commandPlate = Hud(Identify(commands, "Commands"));
            commandPlate.Margin = new Thickness(12);
            commandPlate.Padding = new Thickness(3);
            commandPlate.HorizontalAlignment = HorizontalAlignment.Right;
            commandPlate.VerticalAlignment = VerticalAlignment.Top;
            commandPlate.IsVisible = false;
            footer = Hud(new Border(), 8);
            footer.Margin = new Thickness(12, 12, 12, 18);
            footer.Padding = new Thickness(10, 6);
            footer.VerticalAlignment = VerticalAlignment.Bottom;
            footer.IsHitTestVisible = false;
            footer.IsVisible = false;
            locator = Identify(Surface(new Border(), "Sheet", 12), "Locator");
            locator.Margin = new Thickness(12, 0, 12, 52);
            locator.Padding = new Thickness(9);
            locator.HorizontalAlignment = HorizontalAlignment.Center;
            locator.VerticalAlignment = VerticalAlignment.Bottom;
            locator.IsVisible = false;
            stage = new Grid { Children = { viewport, commandPlate, footer, locator } };
            stage.SizeChanged += (_, _) => FitMapHud();
            var scene = Surface(stage, "MapStage", kind == "Schematic" ? 16 : 14);
            scene.ClipToBounds = true;
            sidePanel = Identify(Surface(new Border(), "Sheet", 14), "SidePanel");
            sidePanel.IsVisible = false;
            sidePanel.Padding = new Thickness(10, 8);
            sidePanel.HorizontalAlignment = HorizontalAlignment.Right;
            panelMotion = CreateSidePanelMotion(kind == "Schematic");
            panelMotion.To(0, true);
            middle = new Grid { ColumnDefinitions = new("*,0"), Children = { scene, sidePanel } };
            middle.SizeChanged += (_, _) => FitPanel();
            Grid.SetRow(middle, 1);
            Root = Identify(new Grid
            {
                Margin = new Thickness(0, 10, 0, 14), RowDefinitions = new("Auto,*"), RowSpacing = kind == "Schematic" ? 12 : 10,
                Children = { strip, middle }
            }, kind);
            canceled = parent.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (host.worldPreview == this) host.ResetWorldPreview();
            }));
            Root.AttachedToVisualTree += (_, _) =>
            {
                if (TopLevel.GetTopLevel(Root) is not Window window || token.IsCancellationRequested) return;
                activity = PCLCS.LauncherActivity.For(window);
                activity.Changed += Pause;
                Pause(activity.Sleeping);
            };
            Root.DetachedFromVisualTree += (_, _) =>
            {
                Unwatch();
                Pause(true);
            };
            BindViewport();
        }

        private void Unwatch()
        {
            if (activity != null) activity.Changed -= Pause;
            activity = null;
        }

        private void Pause(bool value)
        {
            if (paused == value || !value && token.IsCancellationRequested) return;
            paused = value;
            if (paused)
            {
                // Keep the last bitmap and camera. An open can finish preparing
                // its source, but a hidden window must not start a new draw.
                // Only a request interrupted by this pause may be resumed.
                // The cancel button can have fired in this same UI turn.
                if (request is { IsCancellationRequested: false } && !loading)
                {
                    deferred = true;
                    request.Cancel();
                }
                // Release waits on the session's draw lock, not on a UI
                // continuation that may never run during window shutdown.
                if (session != null) work = Task.WhenAll(work, Task.Run(session.ReleaseVoxelResources));
            }
            else if (deferred && !loading && session != null) Schedule(survey: retrySurvey);
        }

        public void Start(Func<CancellationToken, WorldPreviewSession>? open, long seed, string? version)
        {
            token.ThrowIfCancellationRequested();
            if (open == null) SeedControls(seed, version);
            else Schedule(open);
            if (TopLevel.GetTopLevel(host.deck) is MainWindow { IsActive: true }) viewport.Focus();
        }

        public async Task CloseAsync()
        {
            canceled.Dispose();
            Unwatch();
            Pause(true);
            lifetime.Cancel();
            ClearImage();
            try { await work; }
            finally
            {
                lifetime.Dispose();
                if (session != null) await Task.Run(session.Dispose);
            }
        }

        private void SeedControls(long initial, string? version)
        {
            var seed = Identify(Edit("数字或文本种子", initial.ToString(CultureInfo.InvariantCulture)), "SeedInput");
            AutomationProperties.SetName(seed, "世界种子");
            ToolTip.SetTip(seed, "数字或文本种子，按 Enter 生成");
            seed.Width = 182;
            seed.MaxLength = 256;
            var versions = Identify(Combo(SeedWorldSource.Versions, SeedWorldSource.ResolveVersion(version)), "Version");
            bool terrain = WorldPreviewSession.CanPredictTerrain;
            versions.IsVisible = terrain;
            versions.Width = 114;
            AutomationProperties.SetName(versions, "Java 版本");
            void Generate()
            {
                string value = seed.Text?.Trim() ?? "", selected = versions.SelectedItem as string ?? "";
                if (value.Length == 0) seed.Text = value = Random.Shared.NextInt64().ToString(CultureInfo.InvariantCulture);
                bool chunks = !terrain;
                Schedule(t => WorldPreviewSession.OpenSeed(value, selected, chunks, t));
            }
            host.Enter(seed, () => { Generate(); return Task.CompletedTask; });
            var generate = Identify(host.Btn("生成", Generate, true), "Generate");
            generate.Padding = new Thickness(9, 0);
            seedBar.Children.AddRange([seed, Row(versions, generate), headerActions]);
            if (!terrain) seedBar.Children.Add(Hint("此平台支持 Java 版史莱姆区块计算。生物群系与地形预测需要 Windows x64。"));
            Generate();
        }

        private void ShowMessage(string text)
        {
            bool appearing = !notice.IsVisible && text.Length > 0;
            notice.IsVisible = text.Length > 0;
            message.Text = text;
            if (appearing) host.Pages.Resources.ResourceEnter(notice);
        }

        private void ShowSidePanel(bool visible, bool snap = false)
        {
            if (sideOpen == visible && !snap) return;
            // Keep the viewport size stable during the transition. Animating the column
            // width would schedule a fresh CPU map render for every intermediate width.
            sideOpen = sidePanel.IsHitTestVisible = sidePanel.IsEnabled = visible;
            if (visible)
            {
                sidePanel.IsVisible = true;
                if (!docked) locator.IsVisible = false;
            }
            panelMotion.To(visible ? 1 : 0, snap || !host.ResourceMotion);
        }

        private void FitPanel()
        {
            // GlassSchematicPreview reserves a 260 DIP column including its gap.
            // Keep the map and narrow schematics full width beneath a dismissible panel.
            bool wide = materialsButton != null && middle.Bounds.Width >= 620;
            sidePanel.Width = wide ? 248 : Math.Clamp(middle.Bounds.Width - 28, 0, 540);
            sidePanel.Margin = wide ? new Thickness(12, 0, 0, 0) : new Thickness(14, 60, 14, 14);
            if (materialsButton != null) materialsButton.IsVisible = !wide;
            if (panelClose != null) panelClose.IsVisible = !wide;
            if (materialsButton != null) UpdateSchematicStatistics(wide);
            if (wide == docked) return;
            docked = wide;
            middle.ColumnDefinitions[1].Width = new GridLength(wide ? 260 : 0);
            Grid.SetColumn(sidePanel, wide ? 1 : 0);
            ShowSidePanel(wide, snap: true);
        }

        private void SetPanel(string label, Control content)
        {
            var close = panelClose = Identify(host.Symbol("M6,6 L18,18 M6,18 L18,6", "关闭", () => ShowSidePanel(false)), "ClosePanel");
            close.Width = close.Height = 30;
            close.IsVisible = !docked;
            var header = Pair(SingleLine(label, 14, true), close);
            header.MinHeight = 30;
            var scroll = Scroll(content);
            Grid.SetRow(scroll, 1);
            sidePanel.Child = new Grid { RowDefinitions = new("Auto,*"), RowSpacing = 6, Children = { header, scroll } };
        }

        private void ClearImage()
        {
            var previous = image.Source;
            image.Source = null;
            (previous as IDisposable)?.Dispose();
            frost?.Dispose();
            frost = null;
            invalidatePlates?.Invoke();
        }

        private void Present(WorldFrame frame, double opacity = 1)
        {
            bool firstFrame = image.Source == null;
            var pinned = GCHandle.Alloc(frame.Pixels, GCHandleType.Pinned);
            Bitmap result;
            try
            {
                result = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, pinned.AddrOfPinnedObject(),
                    new PixelSize(frame.Width, frame.Height), new Vector(96, 96), frame.Width * 4);
                ClearImage();
                image.Source = result;
                if (host.vm.Data.VisualMode != 2)
                {
                    // One small backdrop per presented frame, shared by every HUD plate.
                    try { frost = WallpaperBitmap.BlurFrame(pinned.AddrOfPinnedObject(), frame.Width, frame.Height, 224); }
                    catch (IOException) { /* Keep the map usable with the solid theme tint. */ }
                }
            }
            finally { pinned.Free(); }
            if (firstFrame && session?.IsSchematic == true) RevealSchematicOverlays();
            if (session?.IsSchematic == true) image.Opacity = opacity;
            else if (firstFrame && host.ResourceMotion)
            {
                // Leave the pan transform and all subsequent interactive frames alone.
                image.Opacity = 0;
                new Motion(image, 0, .22, 1, t => image.Opacity = Motion.Unit(t)).To(1);
            }
            drag.X = drag.Y = 0;
            string backend = frame.FallbackReason == null ? frame.Renderer : $"{frame.Renderer} · {frame.FallbackReason}";
            if (backend != rendererTip && MainWindow.CreateVoxelRenderer != null)
            {
                rendererTip = backend;
                ToolTip.SetTip(title, titleTip + "\n" + backend);
            }
            if (session?.IsSchematic != true)
            {
                ToolTip.SetTip(detail, frame.Detail);
                UpdateMapStatus(frame.Empty);
            }
            ShowMessage(!frame.Empty ? "" : session is { IsSchematic: true } projection ?
                EmptySchematicMessage(projection) : "当前位置没有可见方块，请尝试复位、切换维度或调整高度。");
        }

        // Drain the previous request before reusing a source or releasing native handles.
        // Resize and wheel bursts cancel during the debounce and never build a queue of CPU renders.
        private void Schedule(Func<CancellationToken, WorldPreviewSession>? open = null, bool debounce = false, bool survey = false)
        {
            if (token.IsCancellationRequested || open == null && (session == null || loading)) return;
            deferred = paused && open == null;
            if (deferred) { retrySurvey = survey; return; }
            request?.Cancel();
            request = CancellationTokenSource.CreateLinkedTokenSource(token);
            retryOpen = open;
            retrySurvey = survey;
            retry.IsVisible = false;
            loading = open != null;
            commands.IsEnabled = headerActions.IsEnabled = !loading;
            busy.IsVisible = cancel.IsVisible = true;
            if (loading)
            {
                locator.IsVisible = false;
                if (!docked) ShowSidePanel(false);
                ShowMessage("正在读取预览数据…");
            }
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
                        next.ConfigureVoxelRenderer(MainWindow.CreateVoxelRenderer);
                        ClearImage();
                        if (next.IsSave || next.IsSchematic) title.Text = next.Title;
                        description.Text = next.IsSave ? next.Version ?? "存档实景" : next.Description;
                        titleTip = next.IsSave || next.IsSchematic ? next.Title : next.Title + "\n" + next.Description;
                        rendererTip = "";
                        ToolTip.SetTip(title, titleTip);
                        ToolTip.SetTip(description, next.Description);
                        ResetView();
                        BuildCommands(next, open);
                        loading = false;
                        commands.IsEnabled = headerActions.IsEnabled = true;
                        syncControls?.Invoke();
                        ShowMessage("正在绘制…");
                    }
                    finally { if (old != null) await Task.Run(old.Dispose); }
                    ct.ThrowIfCancellationRequested();
                }
                if (paused) { deferred = true; return; }
                var source = session!;
                var camera = view;
                if (survey)
                {
                    ShowMessage("正在查找附近的群系和结构…");
                    var found = await Task.Run(() => source.SurveyAsync(camera, ct), ct);
                    ct.ThrowIfCancellationRequested();
                    UpdateWorldDrawer(found, camera);
                    ShowMessage("");
                    return;
                }
                if (source.CanAnimateSchematic && image.Source == null && host.ResourceMotion)
                    await AnimateProjection(source, camera, ct);
                ct.ThrowIfCancellationRequested();
                var frame = await Task.Run(() => source.RenderAsync(camera, ct), ct);
                ct.ThrowIfCancellationRequested();
                Present(frame);
                if (!source.IsSchematic && !source.IsSlime && !camera.ThreeD && NeedSurvey(camera, source))
                {
                    try
                    {
                        await Task.Delay(240, ct);
                        var places = await Task.Run(() => source.SurveyAsync(camera, ct), ct);
                        ct.ThrowIfCancellationRequested();
                        UpdateWorldDrawer(places, camera);
                        lastSurvey = camera;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                    catch (Exception error) when (!ct.IsCancellationRequested)
                    {
                        ToolTip.SetTip(detail, "附近信息不可用 · " + error.GetBaseException().Message);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                if (!deferred && !token.IsCancellationRequested && request == current)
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
                    if (!token.IsCancellationRequested)
                    {
                        commands.IsEnabled = headerActions.IsEnabled = true;
                        busy.IsVisible = cancel.IsVisible = false;
                    }
                }
                current.Dispose();
            }
        }
    }
}
