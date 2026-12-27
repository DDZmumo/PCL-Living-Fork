// SPDX-License-Identifier: MPL-2.0
#nullable enable
using Microsoft.Web.WebView2.Core;
using PCLLF.Wpf.Glass;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using JsonSerializer = System.Text.Json.JsonSerializer;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace PCL;

/// <summary>Offscreen WebGL producer. The only visible surface is the existing WPF workbench.</summary>
internal sealed class NeuroScenePlayer : IDisposable
{
    const string Origin = "https://scene.pcl.invalid/";
    const string PackageHash = "3C2B96E8D66FE446763D582F8663D272AFB7E404D3045F56F772DBA1C6452CB1";
    const string MachineHash = "3C3D682C5F6D58F0707D9C04B734946ECEDFB762EE057DC22DA8146249F5E707";
    // Repository scenes retain the layers and embed only the playback-size silent video.
    const string PackedComposition = "290AF4C73F3D7524BE143F5DAA414B3BE29066D43DDE9E828143886FB144196A";
    const string PackedMachine = "45F0A13F5C432D09A3C6778932EDBB5D5ABED359F952096A9E0C4C2215C93D52";
    const int Width = 1600, Height = 900, Bytes = Width * Height * 4;
    // One slot in WPF, one for WebGL. Only the latest pending frame is consumed.
    readonly CoreWebView2SharedBuffer?[] slots = new CoreWebView2SharedBuffer[2];
    readonly FormMain owner;
    readonly Image image;
    readonly Action changed, positionLayers, retireHidden;
    readonly Func<bool> showScreens;
    readonly FrameworkElement viewport;
    FloatingScreenLayer[]? layers;
    FloatingScreens? screens;
    readonly DispatcherTimer watchdog;
    readonly SceneWallpaperFrames frames = new(Width, Height);
    CoreWebView2Environment? env;
    CoreWebView2Controller? controller;
    CoreWebView2? browser;
    HwndSource? surface;
    byte[]? package;
    int packageLength;
    bool ready, disposed, paused, resizing, moving, pointerQueued;
    internal int Preset { get; }
    readonly bool enterCards, allowNative;
    VideoWallpaperPlayback? native;
    internal bool UsesNativeVideo { get; private set; }
    System.Windows.Media.ImageDrawing? movingBackdrop;
    Rect backdropOrigin;
    double backdropDepth;
    int pending = -1;
    bool ticking, presenting, resizedSinceTick;
    DecorationCadence cadence;
    long lastFrame, interactionUntil;
    bool backgroundRate;
    double px = .5, py = .5;
    internal bool HasPicture { get; private set; }
    internal bool IsPaused => paused;
    internal bool ParallaxEnabled { get; private set; }
    internal SceneWallpaperFrames Output => frames;

    internal NeuroScenePlayer(FormMain owner, Image image, FrameworkElement viewport, Func<bool> showScreens, Action changed, int preset, bool enterCards, bool allowNative, Action retireHidden)
    {
        Preset = preset;
        this.allowNative = allowNative;
        this.retireHidden = retireHidden;
        this.enterCards = enterCards;
        this.owner = owner;
        this.image = image;
        this.viewport = viewport;
        this.showScreens = showScreens;
        this.changed = changed;
        positionLayers = PositionLayers;
        watchdog = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher) { Interval = TimeSpan.FromSeconds(2) };
        watchdog.Tick += CheckFrames;
        ParallaxEnabled = Settings.Get<bool>(Settings.NeuroParallaxKey);
        Settings.NeuroParallaxChanged += OnParallaxChanged;
    }

    internal async void Start()
    {
        NeuroSceneOptions.Error = "";
        NeuroSceneOptions.Frames = 0;
        NeuroSceneOptions.VideoWidth = NeuroSceneOptions.VideoHeight = 0;
        lastFrame = Environment.TickCount64;
        watchdog.Start();
        try {
            // Only the two reviewed local revisions are served. Machine Love
            // already has one 1080p video and three native particle emitters.
            var loaded = await Task.Run(() => {
                bool machine = Preset == 1;
                string? path = machine ? NeuroSceneOptions.MachinePackage : NeuroSceneOptions.Package;
                if (path == null) throw new FileNotFoundException("未安装所选的创意工坊壁纸。");
                using var file = NeuroSceneOptions.OpenRead(path);
                bool compact = file.Length == (machine ? 9392144 : 11143868);
                if (!compact && (NeuroSceneOptions.Embedded(path) || file.Length != (machine ? 20033672 : 26575339)))
                    throw new InvalidDataException("场景包已更改。");
                // The inflater already owns a fresh writable buffer for this
                // scene. Reuse it during layer extraction instead of copying it.
                byte[] data;
                if (file is MemoryStream memory && memory.TryGetBuffer(out var bytes) &&
                    bytes.Offset == 0 && bytes.Array?.Length == file.Length) {
                    data = bytes.Array;
                } else {
                    data = new byte[(int)file.Length];
                    file.ReadExactly(data);
                }
                string hash = Convert.ToHexString(SHA256.HashData(data));
                string expected = compact ? (machine ? PackedMachine : PackedComposition) : (machine ? MachineHash : PackageHash);
                if (hash != expected)
                    throw new InvalidDataException("场景文件与预览版本不匹配。");
                int length = data.Length;
                FloatingScreenLayer[]? backdrop = null;
                var screens = machine ? MachineLoveAssets.Extract(data) :
                    FloatingScreenAssets.ExtractScene(data, compact, allowNative, out length, out backdrop);
                return (data, screens, length, backdrop);
            });
            if (disposed) return;
            layers = loaded.screens;
            if (loaded.backdrop != null) {
                UsesNativeVideo = true;
                StartNative(loaded.backdrop);
                return;
            }
            package = loaded.data;
            packageLength = loaded.length;
            var options = new CoreWebView2EnvironmentOptions {
                AdditionalBrowserArguments = "--disable-background-timer-throttling --disable-renderer-backgrounding --disable-backgrounding-occluded-windows --disable-features=CalculateNativeWinOcclusion --autoplay-policy=no-user-gesture-required"
            };
            string profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PCL Living Fork", "NeuroScenePreview", "WebView2");
            var runtime = await CoreWebView2Environment.CreateAsync(null, profile, options);
            if (disposed) return;
            env = runtime;
            // A top-level WebView host can activate the launcher synchronously
            // on WM_DESTROY, cancelling game sleep and recreating itself. Keep
            // it offscreen as a non-interactive child of the existing window.
            var parent = new WindowInteropHelper(owner).Handle;
            if (parent == IntPtr.Zero) throw new InvalidOperationException("尚未创建壁纸宿主窗口。");
            surface = new HwndSource(new HwndSourceParameters("PCL NeuroScene renderer", Width, Height) {
                ParentWindow = parent, PositionX = -30000, PositionY = -30000,
                WindowStyle = 0x58000000, // WS_CHILD | WS_VISIBLE | WS_DISABLED
                ExtendedWindowStyle = 0x08000000 // WS_EX_NOACTIVATE
            });
            var ctrl = await runtime.CreateCoreWebView2ControllerAsync(surface.Handle);
            if (disposed) { ctrl.Close(); return; }
            controller = ctrl;
            ctrl.ShouldDetectMonitorScaleChanges = false;
            ctrl.RasterizationScale = 1;
            ctrl.Bounds = new System.Drawing.Rectangle(0, 0, Width, Height);
            ctrl.IsVisible = true;
            browser = ctrl.CoreWebView2;
            browser.IsMuted = true;
            browser.Settings.AreHostObjectsAllowed = false;
            browser.Settings.AreDefaultContextMenusEnabled = false;
            browser.Settings.AreBrowserAcceleratorKeysEnabled = false;
            browser.Settings.AreDevToolsEnabled = false;
            browser.Settings.AreDefaultScriptDialogsEnabled = false;
            browser.Settings.IsWebMessageEnabled = true;
            browser.NavigationStarting += (_, e) => e.Cancel = e.Uri != Origin + "index.html";
            browser.NewWindowRequested += (_, e) => e.Handled = true;
            browser.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            browser.ProcessFailed += (_, e) => Fail("WebView2 进程异常 " + e.ProcessFailedKind);
            browser.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            browser.WebResourceRequested += Resource;
            browser.WebMessageReceived += Message;
            browser.Navigate(Origin + "index.html");
        } catch (Exception ex) { Fail(ex.Message); }
    }

    void Resource(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (disposed || env == null) return;
        try {
            string url = e.Request.Uri;
            string name = url.StartsWith(Origin, StringComparison.Ordinal) ? url[Origin.Length..] : "";
            Stream? body = name switch {
                "index.html" or "bridge.js" => typeof(NeuroScenePlayer).Assembly.GetManifestResourceStream("NeuroScene." + name),
                "webwallgl.global.min.js" => NeuroSceneOptions.OpenRead(Path.Combine(NeuroSceneOptions.Assets, name)),
                "scene.pkg" when package != null => new MemoryStream(package, 0, packageLength, writable: false),
                "project.json" => new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new {
                    type = "scene", file = "scene.json", title = Preset == 1 ? "Machine Love" : "你的构成"
                })),
                _ => null
            };
            string mime = name switch { "index.html" => "text/html; charset=utf-8", "project.json" => "application/json",
                "scene.pkg" => "application/octet-stream", _ => "application/javascript" };
            e.Response = body == null ? env.CreateWebResourceResponse(null, 404, "Not found", "") :
                env.CreateWebResourceResponse(body, 200, "OK", "Cache-Control: no-store\r\nContent-Type: " + mime);
        } catch (Exception ex) {
            e.Response = env.CreateWebResourceResponse(null, 500, "Unavailable", "");
            Fail(ex.Message);
        }
    }

    void Message(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (disposed || browser == null || env == null || e.Source != Origin + "index.html") return;
        try {
            using var json = JsonDocument.Parse(e.WebMessageAsJson);
            var root = json.RootElement;
            switch (root.GetProperty("type").GetString()) {
                case "ready" when !ready:
                    ready = true;
                    for (int i = 0; i < slots.Length; i++) {
                        var slot = slots[i] = env.CreateSharedBuffer(Bytes);
                        browser.PostSharedBufferToScript(slot, CoreWebView2SharedBufferAccess.ReadWrite,
                            JsonSerializer.Serialize(new { id = i, width = Width, height = Height }));
                    }
                    if (resizing) Send(new { type = "fps", fps = 24 });
                    if (paused) Send(new { type = "pause" });
                    break;
                case "video":
                    NeuroSceneOptions.VideoWidth = root.GetProperty("width").GetInt32();
                    NeuroSceneOptions.VideoHeight = root.GetProperty("height").GetInt32();
                    break;
                case "error":
                    Fail(root.GetProperty("message").GetString() ?? "WebWallGL 运行异常");
                    break;
                case "frame":
                    int id = root.GetProperty("id").GetInt32();
                    if ((uint)id >= slots.Length || slots[id] == null ||
                        root.GetProperty("width").GetInt32() != Width || root.GetProperty("height").GetInt32() != Height)
                        throw new InvalidDataException("场景帧尺寸异常。");
                    if (paused) {
                        Send(new { type = "release", id });
                        break;
                    }
                    lastFrame = Environment.TickCount64;
                    NeuroSceneOptions.PointerX = root.GetProperty("x").GetDouble();
                    NeuroSceneOptions.PointerY = root.GetProperty("y").GetDouble();
                    // Retain only the newest slot until WPF presents it. Returning
                    // a superseded slot prevents a queue of stale video frames.
                    ReleasePending();
                    pending = id;
                    SetClock(true);
                    break;
            }
        } catch (Exception ex) { Fail(ex.Message); }
    }

    void ReleasePending()
    {
        if (pending < 0) return;
        int id = pending;
        pending = -1;
        Send(new { type = "release", id });
    }

    void SetClock(bool active)
    {
        if (ticking == active) return;
        ticking = active;
        cadence = default;
        if (active) DecorationClock.Add(Render);
        else DecorationClock.Remove(Render);
    }

    void Render(TimeSpan now)
    {
        // Live resize already presents from SizeChanged. Do not blur the same
        // scene twice per display tick. A stationary grip still animates.
        bool resized = resizedSinceTick;
        resizedSinceTick = false;
        if (!ticking || paused || disposed) return;
        // Keep the full foreground rate during interaction. At rest behind
        // another app, follow the normal wallpaper budget before frame copies.
        bool background = !owner.IsActive && !owner.IsMouseOver && !moving && !resizing &&
            Environment.TickCount64 >= interactionUntil && !NeuroSceneOptions.Switching;
        if (backgroundRate != background) {
            backgroundRate = background;
            native?.SetWindowActivity(!background, false, false);
            if (native == null) Send(new { type = "fps", fps = background ? 12 : resizing ? 24 : 30 });
        }
        if (!cadence.Take(now, background ? 24 : 60, out _) || resized) return;
        if (pending >= 0 || screens is { Visible: true }) Present();
    }

    void PresentResize() => resizedSinceTick = Present();

    // A resize or visibility change also needs a matching frost sample before
    // presentation, even when the video producer hasn't supplied another frame.
    bool Present()
    {
        if (disposed || paused || presenting) return false;
        presenting = true;
        try {
            if (pending < 0)
                return HasPicture && frames.TryPresentLayers(image.RenderSize, 0, positionLayers);
            unsafe {
                var buffer = slots[pending]!;
                if (!frames.TryPresentWebGL(new ReadOnlySpan<byte>(buffer.Buffer.ToPointer(), Bytes),
                    image.RenderSize, 0, positionLayers)) return false;
            }
            ReleasePending();
            FramePresented();
            return true;
        } catch (Exception ex) { Fail(ex.Message); return false; }
        finally { presenting = false; }
    }

    void FramePresented()
    {
        NeuroSceneOptions.Frames++;
        if (HasPicture) return;
        HasPicture = true;
        interactionUntil = Environment.TickCount64 + 2300;
        package = null;
        owner.PreviewMouseMove += Move;
        owner.MouseLeave += Leave;
        NeuroSceneOptions.Pointer = Pointer;
        owner.Dispatcher.InvokeAsync(() => {
            if (disposed) return;
            try {
                screens = new FloatingScreens(owner, viewport, frames, layers!, PresentResize, ribbons: Preset == 1, enterCards);
                layers = null;
                screens.SetResizing(resizing);
                screens.SetMoving(moving);
                changed();
                UpdateScreens();
            } catch (Exception ex) { Fail(ex.Message); }
        }, DispatcherPriority.Render);
    }

    void StartNative(FloatingScreenLayer[] backdrop)
    {
        foreach (var layer in backdrop) {
            var bounds = new Rect((layer.CenterX - layer.Width / 2) / 1920,
                (layer.CenterY - layer.Height / 2) / 1080, layer.Width / 1920, layer.Height / 1080);
            var drawing = frames.AddPlane(layer.Image, bounds, backgroundPlane: true);
            if (layer.Depth == 0) continue;
            movingBackdrop = drawing;
            backdropOrigin = drawing.Rect;
            backdropDepth = layer.Depth * Width / 1920;
        }
        native = VideoWallpaperPlayback.PlayScene709(FloatingScreenAssets.CachedVideoPath, owner.Dispatcher, paused,
            (_, error) => owner.Dispatcher.InvokeAsync(() => Fail(error.Message)), VideoFrame);
    }

    void PositionLayers()
    {
        if (screens == null) return;
        screens.Present(px, py, showScreens(), ParallaxEnabled);
        if (movingBackdrop == null) return;
        var rect = backdropOrigin;
        if (ParallaxEnabled) rect.Offset(screens.CameraOffset * backdropDepth);
        if (movingBackdrop.Rect != rect) movingBackdrop.Rect = rect;
    }

    void VideoFrame(ReadOnlySpan<byte> pixels, int width, int height)
    {
        if (disposed || paused || presenting) return;
        // The 1920 x 1080 scene places its video centre at x=1006.89.
        // Some H.264 decoders switch to the padded macroblock size on their
        // first NV12 sample. The picture begins at (0,0); skip right/bottom
        // padding but retain the coded width as the source row stride.
        const int visibleWidth = 1762;
        int left = (int)Math.Round(visibleWidth * .5 - 1006.89001 * Width / 1920);
        if ((width, height) is not ((visibleWidth, Height) or (1776, 912))) {
            Fail("背景视频尺寸与场景不符。");
            return;
        }
        presenting = true;
        try {
            lastFrame = Environment.TickCount64;
            if (!frames.TryPresentVideo(pixels[(left * 4)..], width * 4, image.RenderSize, positionLayers)) return;
            NeuroSceneOptions.VideoWidth = visibleWidth;
            NeuroSceneOptions.VideoHeight = Height;
            NeuroSceneOptions.PointerX = px;
            NeuroSceneOptions.PointerY = py;
            resizedSinceTick = true;
            SetClock(true);
            FramePresented();
        } catch (Exception ex) { Fail(ex.Message); }
        finally { presenting = false; }
    }

    void Send(object message)
    {
        if (disposed || !ready || browser == null) return;
        try { browser.PostWebMessageAsJson(JsonSerializer.Serialize(message)); }
        catch (Exception ex) { Fail(ex.Message); }
    }
    void OnParallaxChanged()
    {
        if (owner.Dispatcher.HasShutdownStarted) return;
        if (!owner.Dispatcher.CheckAccess()) {
            owner.Dispatcher.InvokeAsync(OnParallaxChanged);
            return;
        }
        if (disposed) return;
        bool enabled = Settings.Get<bool>(Settings.NeuroParallaxKey);
        if (ParallaxEnabled == enabled) return;
        ParallaxEnabled = enabled;
        if (enabled) {
            if (HasPicture && !paused && owner.IsMouseOver) TrackPointer(Mouse.GetPosition(image));
            return;
        }

        // Centre the existing renderer without touching playback, timers or the
        // wallpaper transition. The next web frame echoes the new pointer.
        px = py = .5;
        Send(new { type = "pointer", x = px, y = py });
        if (screens == null) return;
        screens.ResetPointer();
        // Recompose both sharp and frosted layers even on a paused scene.
        if (!presenting) frames.TryPresentLayers(image.RenderSize, 0, positionLayers);
    }

    void Move(object sender, MouseEventArgs e)
    {
        if (ParallaxEnabled && !paused) TrackPointer(e.GetPosition(image));
    }
    void TrackPointer(Point point)
    {
        if (image.ActualWidth < 1 || image.ActualHeight < 1) return;
        Pointer(point.X / image.ActualWidth, point.Y / image.ActualHeight);
    }
    void Leave(object sender, MouseEventArgs e) => Pointer(.5, .5);
    void Pointer(double x, double y)
    {
        if (!ParallaxEnabled || disposed) return;
        interactionUntil = Environment.TickCount64 + 1800;
        px = Math.Clamp(x, 0, 1);
        py = Math.Clamp(y, 0, 1);
        if (native != null || pointerQueued || paused) return;
        pointerQueued = true;
        owner.Dispatcher.InvokeAsync(() => {
            pointerQueued = false;
            if (ParallaxEnabled) Send(new { type = "pointer", x = px, y = py });
        }, DispatcherPriority.Render);
    }
    internal void SetMoving(bool value)
    {
        moving = value;
        screens?.SetMoving(value);
    }

    internal void SetResizing(bool value)
    {
        if (disposed || resizing == value) return;
        resizing = value;
        screens?.SetResizing(value);
        if (native == null) Send(new { type = "fps", fps = value ? 24 : 30 });
    }

    internal void UpdateScreens()
    {
        if (screens == null || screens.Visible == showScreens()) return;
        if (paused) screens.SetVisible(showScreens());
        else Present();
    }
    internal void SetPaused(bool value)
    {
        if (disposed || paused == value) return;
        paused = value;
        native?.SetPaused(value);
        if (paused) ReleasePending();
        SetClock(!paused && HasPicture);
        lastFrame = Environment.TickCount64;
        Send(new { type = value ? "pause" : "resume" });
    }
    void CheckFrames(object? sender, EventArgs args)
    {
        long idle = Environment.TickCount64 - lastFrame;
        // The native decoder has its own 5 s standby. A hidden WebView, on the
        // other hand, retains its whole renderer until the controller closes.
        if (paused && native == null && HasPicture && idle >= 6000 && owner.WindowState == WindowState.Minimized) {
            retireHidden();
            return;
        }
        if (!paused && idle > 20000) Fail("场景渲染等待超时。");
    }
    void Fail(string reason)
    {
        if (disposed || !watchdog.IsEnabled) return;
        watchdog.Stop();
        NeuroSceneOptions.Error = reason;
        // Never close a controller reentrantly in a WebView2 event.
        owner.Dispatcher.InvokeAsync(() => {
            if (disposed) return;
            Dispose();
            changed();
        });
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Settings.NeuroParallaxChanged -= OnParallaxChanged;
        SetClock(false);
        watchdog.Stop();
        native?.Dispose();
        native = null;
        screens?.Dispose();
        screens = null;
        layers = null;
        owner.PreviewMouseMove -= Move;
        owner.MouseLeave -= Leave;
        NeuroSceneOptions.Pointer = null;
        NeuroSceneOptions.PointerX = NeuroSceneOptions.PointerY = .5;
        if (browser != null) {
            browser.WebMessageReceived -= Message;
            browser.WebResourceRequested -= Resource;
        }
        try { controller?.Close(); } catch (System.Runtime.InteropServices.COMException) { }
        foreach (var buffer in slots) buffer?.Dispose();
        Array.Clear(slots);
        surface?.Dispose();
        browser = null;
        controller = null;
        surface = null;
        env = null;
        package = null;
    }
}
