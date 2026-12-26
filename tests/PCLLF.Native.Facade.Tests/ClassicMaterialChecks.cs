// SPDX-License-Identifier: MPL-2.0
extern alias classic;
extern alias classicPresentation;
extern alias classicWpf;
using ClassicEffects = classicWpf::PCLLF.Wpf.Glass.UiEffects;
using ClassicSession = classicWpf::PCLLF.Wpf.Glass.UiEffectSession;
using ClassicFailure = classicWpf::PCLLF.Wpf.Glass.UiEffectFailure;
using ClassicCard = classicPresentation::PCLLF.Presentation.Controls.MyCardView;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClassicWindow = classic::PCL.FormMain;
using Shell = classic::PCL.ModMain;
using Motion = classic::PCL.ModAnimation;
using Frost = classicPresentation::PCLLF.Presentation.Controls.ClassicFrost;
using ClassicMotion = classicWpf::PCLLF.Wpf.Motion.MotionPreferences;
using ClassicVideo = classic::PCL.GlassVideoWallpaper;
using PCLCS;

namespace PCLLF.Native.Facade.Tests;

internal static class ClassicMaterialChecks {
    private static void CheckVideoProfile(ClassicWindow window, Panel host, Border slice, string path) {
        var cache = classic::PCL.Settings.Entries[VisualProfiles.Key].ValueCache;
        bool hadValue = cache.TryGetValue("", out var original);
        var service = typeof(ClassicVideo);
        var reader = Native.Field(service, "_synchronized");
        void Switch(VisualProfile mode) {
            cache[""] = (int)mode;
            Native.Call(typeof(ClassicWindow), "ApplyClassicVisualProfile", window);
            ClassicVideo.SetWindowActivity(true, false);
            window.UpdateLayout();
        }
        try {
            host.Background = ClassicVideo.Create(path, true);
            Switch(VisualProfile.Balanced);
            VisualAssetChecks.Pump(() => ClassicVideo.PairedFrost is { Width: > 0 } && slice.Background is ImageBrush &&
                slice.Effect == null, "classic paired video frost", 10000);
            var decoder = reader.GetValue(null)!;
            var material = ((ImageBrush)slice.Background).ImageSource;
            var drawing = (GeometryDrawing)((DrawingImage)material).Drawing;
            var sample = (ImageBrush)drawing.Brush;
            Native.Check(ReferenceEquals(sample.ImageSource, ClassicVideo.PairedFrost), "Classic card decoded a separate video.");
            var brush = (ImageBrush)host.Background;
            brush.Stretch = Stretch.None;
            brush.TileMode = TileMode.Tile;
            brush.ViewportUnits = BrushMappingMode.Absolute;
            brush.Viewport = new Rect(0, 0, 420, 200);
            window.UpdateLayout();
            Native.Check(sample.Stretch == brush.Stretch && sample.TileMode == brush.TileMode && sample.Viewport == brush.Viewport &&
                sample.ViewportUnits == brush.ViewportUnits, "Classic video material lost its tile layout.");
            int changed = 0;
            void Count(object? sender, EventArgs args) => ++changed;
            ClassicVideo.PairedFrost!.Changed += Count;
            try { VisualAssetChecks.Pump(() => changed > 3, "classic paired frame updates"); }
            finally { ClassicVideo.PairedFrost!.Changed -= Count; }
            Native.Check(ReferenceEquals(material, ((ImageBrush)slice.Background).ImageSource),
                "Classic video rebuilt the drawing on each frame.");
            Switch(VisualProfile.Quality);
            Native.Check(ReferenceEquals(decoder, reader.GetValue(null)) && (int)Native.Get(decoder, "_windowRate")! ==
                VisualProfiles.VideoRate(VisualProfile.Quality, true, false, RenderCapability.Tier == 0 ||
                    RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly || ClassicEffects.IsCpu(window)), "Quality profile restarted playback or ignored its rate.");
            Switch(VisualProfile.Performance);
            Native.Check(reader.GetValue(null) == null && !slice.IsVisible && ClassicVideo.Source is BitmapSource { PixelWidth: > 0 },
                "Classic performance mode retained the decoder or lost the wallpaper.");
            Switch(VisualProfile.Balanced);
            VisualAssetChecks.Pump(() => reader.GetValue(null) is { } resumed && !ReferenceEquals(decoder, resumed) &&
                ClassicVideo.PairedFrost is { Width: > 0 } && slice.IsVisible && slice.Background is ImageBrush,
                "classic video resumed with frost", 10000);
            Console.WriteLine("PASS classic video: paired frost, tiles, live quality change, freeze, release and resume.");
        } finally {
            ClassicVideo.Stop();
            host.Background = null;
            if (hadValue) cache[""] = original!; else cache.TryRemove("", out _);
            Native.Call(typeof(ClassicWindow), "ApplyClassicVisualProfile", window);
        }
    }

    internal static void Run(ClassicWindow window) {
        var previous = Shell.FrmMain;
        var queue = Shell.WaitingMyMsgBox;
        var groups = Motion.AniGroups;
        var last = Native.Field(typeof(Motion), "AniLastTick");
        var tick = last.GetValue(null);
        var speed = classic::PCL.Settings.Entries["SystemDebugAnim"].ValueCache;
        bool saved = speed.TryGetValue("", out var value);
        try {
            Native.Check(!Motion.AniRunning, "Do not advance a live animation worker.");
            Motion.AniGroups = new();
            speed[""] = 9;
            window.Show();
            VisualAssetChecks.Drain();
            Shell.FrmMain = window;
            Shell.WaitingMyMsgBox = new();
            var host = (Panel)window.FindName("ImgBack");
            var material = new Frost { CornerRadius = new CornerRadius(6), Width = 160, Height = 110 };
            var container = (Border)window.FindName("PanMainRight");
            container.Child = material;
            var pixels = new byte[320*180*4];
            for (int i = 0; i < pixels.Length; i += 4) {
                pixels[i+3] = 255;
                pixels[i+((i/4)%320<160?2:0)] = 255;
            }
            var image = BitmapSource.Create(320,180,96,96,PixelFormats.Pbgra32,null,pixels,1280);
            image.Freeze();
            var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill, Opacity = .8 };
            host.Opacity = .75;
            host.Background = brush;
            var slice = (Border)material.Children[0];
            VisualAssetChecks.Pump(() => slice.IsVisible && slice.Background is ImageBrush, "real ImgBack shared image");
            var first = ((ImageBrush)slice.Background).ImageSource;
            Native.Check(Math.Abs(slice.Background.Opacity - .6) < .001 && material.TintOpacity == .8,
                "Actual classic host opacity was not combined.");
            material.Visibility = Visibility.Collapsed;
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            Native.Check(Native.Get(material, "_backdrop") == null && !(bool)Native.Get(material, "_attached")! &&
                !slice.IsVisible && ((ImageBrush)slice.Background).ImageSource == null,
                "A collapsed classic card still observes its wallpaper or retains the texture.");
            material.Visibility = Visibility.Visible;
            window.UpdateLayout();
            VisualAssetChecks.Pump(() => slice.IsVisible && slice.Background is ImageBrush resumed &&
                resumed.ImageSource == first, "reattach the original shared picture on a classic card");
            Console.WriteLine("PASS suspended classic card listeners and resume without another blur.");
            if (RenderCapability.Tier > 0 && RenderOptions.ProcessRenderMode != RenderMode.SoftwareOnly &&
                !ClassicEffects.IsCpu(host) && !SystemParameters.HighContrast) {
                int standard = ((BitmapSource)first).PixelWidth;
                ClassicMotion.SetProfile(VisualProfile.Quality);
                VisualAssetChecks.Pump(() => slice.Background is ImageBrush { ImageSource: BitmapSource detail } &&
                    detail.PixelWidth > standard, "classic higher-detail frost");
                ClassicMotion.SetProfile(VisualProfile.Balanced);
                VisualAssetChecks.Pump(() => slice.Background is ImageBrush balanced && balanced.ImageSource == first,
                    "restore classic cached balanced sample");
            }
            ClassicMotion.SetProfile(VisualProfile.Performance);
            Native.Check(!slice.IsVisible && material.TintOpacity == 1 && Native.Get(material, "_backdrop") == null &&
                !(bool)Native.Get(material, "_attached")!, "Performance mode still watches the classic wallpaper.");
            ClassicMotion.SetProfile(VisualProfile.Balanced);
            window.UpdateLayout();
            VisualAssetChecks.Pump(() => slice.IsVisible && slice.Background is ImageBrush shared &&
                shared.ImageSource != null, "reattach classic blur on profile change");
            Console.WriteLine("PASS live classic wallpaper detachment and restoration.");
            if (Environment.GetEnvironmentVariable("PCLLF_CLASSIC_VIDEO_PROFILE") is { Length: > 0 } path) {
                CheckVideoProfile(window, host, slice, path);
                host.Effect = null;
                host.Opacity = .75;
                host.Background = brush;
                window.UpdateLayout();
                VisualAssetChecks.Pump(() => slice.Background is ImageBrush shared && shared.ImageSource != null, "restore classic test image");
                first = ((ImageBrush)slice.Background).ImageSource;
            }
            brush.TileMode = TileMode.FlipXY;
            window.UpdateLayout();
            VisualAssetChecks.Pump(() => slice.Background is VisualBrush live && live.Visual == host, "tiled fallback on ImgBack");
            brush.TileMode = TileMode.None;
            window.UpdateLayout();
            VisualAssetChecks.Pump(() => slice.Background is ImageBrush shared && shared.ImageSource == first, "reuse stable wallpaper after tiling");
            host.Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 8 };
            Native.Check(slice.Background is VisualBrush && slice.Effect != null, "Complex classic brush bypassed the live fallback.");
            host.Effect = null;
            Native.Check(slice.Background is ImageBrush, "Removing host effect did not restore cached frost.");
            Console.WriteLine("PASS classic live ImgBack, host plus brush alpha, tiling, effect fallback and shared restoration.");
            if (ClassicEffects.Available) {
                var card = new classic::PCL.MyCard { Width = 300, Height = 140, Title = "Card" };
                container.Child = card;
                var frost = (Frost)Native.Field(typeof(ClassicCard), "frost").GetValue(card)!;
                var tint = (Border)Native.Field(typeof(ClassicCard), "tint").GetValue(card)!;
                var baseLayer = (Grid)tint.Parent;
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                Native.Check(frost.IsVisible && ((Border)frost.Children[0]).Background is ImageBrush, "The production card did not acquire shared frost.");
                byte[] Sample(int mode) {
                    ClassicEffects.SetBackend(window, mode);
                    window.UpdateLayout();
                    VisualAssetChecks.Drain();
                    var image = new RenderTargetBitmap(300, 140, 96, 96, PixelFormats.Pbgra32);
                    image.Render(baseLayer);
                    byte[] pixel = new byte[4];
                    image.CopyPixels(new Int32Rect(150, 70, 1, 1), pixel, 4, 0);
                    return pixel;
                }
                var reference = Sample(0);
                var gpu = Sample(1);
                bool canShade = ClassicEffects.CanUseShader(frost);
                Native.Check(!canShade || frost.Effect != null && tint.Opacity == 0 && frost.Clip == null &&
                    card.Effect == null && reference[3] > 200 && reference.Zip(gpu, (a,b) => Math.Abs(a-b)).Max() <= 3,
                    $"Classic composition missed or duplicated the tint: frozen={tint.Background?.IsFrozen} alpha={tint.Opacity} " +
                    $"size={frost.RenderSize} ref={string.Join(',',reference)} gpu={string.Join(',',gpu)}.");
                if (canShade) {
                    var sessionProperty = (DependencyProperty)Native.Field(typeof(ClassicSession), "SessionProperty").GetValue(null)!;
                    var session = (ClassicSession)window.GetValue(sessionProperty);
                    session.Request(1);
                    VisualAssetChecks.Drain();
                    Native.Call(typeof(ClassicSession), "Fail", null, frost, ClassicFailure.Glass, new ArgumentException("fixture"));
                    VisualAssetChecks.Drain();
                    Native.Check(ClassicEffects.GetBackend(window) == 1 && frost.Effect == null && frost.Clip != null &&
                        Math.Abs(tint.Opacity - .8) < .001 && reference.SequenceEqual(Sample(1)),
                        "A glass failure did not restore classic tint and clipping independently.");
                    session.Request(0);
                    Console.WriteLine("PASS classic isolated shader failure restored clipping and tint.");
                }
                var cpu = Sample(2);
                Native.Check(frost.Effect == null && frost.Clip != null && Math.Abs(tint.Opacity-.8)<.001 && reference.SequenceEqual(cpu),
                    "Classic WPF fallback did not restore the original card.");
                ClassicEffects.SetBackend(window, 0);
                Console.WriteLine($"PASS classic MyCard composition eligible={canShade} cpu={string.Join(',',cpu)} gpu={string.Join(',',gpu)}");
            }
            var panel = (Grid)window.FindName("PanMsg");
            void Advance() {
                for (int i = 0; i < 14; ++i) {
                    last.SetValue(null, classic::PCL.ModBase.GetTimeMs());
                    Motion.AniTimer(40);
                }
                window.UpdateLayout();
                VisualAssetChecks.Drain();
            }
            for (int round = 0; round < 8; ++round) {
                var report = round % 2 != 0;
                var message = new Shell.MyMsgBoxConverter { Type = Shell.MyMsgBoxType.Text, Title = report ? "Minecraft 出现错误" : "确认",
                    Button1 = "确定", Button2 = "取消", IsWarn = report, ForceWait = true,
                    Text = report ? string.Join("\n", Enumerable.Range(1, 120).Select(i => "Local report " + i)) : "Local test" };
                var next = new Shell.MyMsgBoxConverter { Type = Shell.MyMsgBoxType.Text, Title = "二次确认", Text = "Local test" };
                Shell.WaitingMyMsgBox.Enqueue(message);
                Shell.WaitingMyMsgBox.Enqueue(next);
                foreach (var expected in new[] { message, next }) {
                    var started = Stopwatch.GetTimestamp();
                    Shell.MyMsgBoxTick();
                    window.UpdateLayout();
                    VisualAssetChecks.Drain();
                    Native.Check(panel.Children.Count == 1 && panel.Children[0] is classic::PCL.MyMsgText,
                        "Classic queue did not use the actual text controller.");
                    var text = (classic::PCL.MyMsgText)panel.Children[0];
                    Advance();
                    Native.Check(panel.IsVisible && text.IsVisible && text.Opacity > .99 && text.LabTitle.Text == expected.Title,
                        "Classic callback lost the active dialog.");
                    var open = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    ComponentDispatcher.PushModal();
                    text.Btn1_Click();
                    Advance();
                    Native.Check(expected.IsExited && panel.Children.Count == 0 && !ComponentDispatcher.IsThreadModal,
                        "Classic close left a dialog or modal wait behind.");
                    Console.WriteLine($"PANMSG,{round},{ReferenceEquals(expected, next)},{open:F3},{Stopwatch.GetElapsedTime(started).TotalMilliseconds:F3}");
                }
                Native.Check(panel.Visibility == Visibility.Collapsed && !panel.IsVisible,
                    "An empty drag layer still blocks classic window clicks until the next message tick.");
                Shell.MyMsgBoxTick();
                Native.Check(panel.Visibility == Visibility.Collapsed, "Classic scrim survived the queue.");
            }
            Console.WriteLine("PASS PanMsg two-step confirmation, long crash report and input release, 16 dialogs.");
            var appearance = new classic::PCL.PageSetupUI();
            var profiles = appearance.PanMain.Children.OfType<classic::PCL.MyCard>().Single(card => card.Title == "视觉效果");
            appearance.PanMain.Children.Remove(profiles);
            var picker = LogicalTreeHelper.GetChildren(profiles).OfType<classic::PCL.VisualProfilePicker>().Single();
            container.Child = new StackPanel { Margin = new Thickness(12), MaxWidth = 720, Children = { profiles } };
            window.UpdateLayout();
            VisualAssetChecks.Pump(() => picker.IsLoaded && picker.ActualWidth > 0, "classic loaded profile choices");
            var choices = ((Panel)picker.Children[0]).Children.OfType<RadioButton>().ToArray();
            foreach (var mode in new[] { VisualProfile.Quality, VisualProfile.Performance, VisualProfile.Balanced }) {
                var button = choices[(int)mode];
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                window.UpdateLayout();
                Native.Check(button.IsChecked == true && ClassicMotion.Profile == mode &&
                    classic::PCL.Settings.Get<int>(VisualProfiles.Key) == (int)mode, "Classic profile click did not update the running frontend.");
                PCL.ModBase.IniClearCache("Setup");
                PCL.Settings.Entries[VisualProfiles.Key].ValueCache.Clear();
                Native.Check(PCL.Settings.Get<int>(VisualProfiles.Key) == (int)mode, "Modern cold read missed the classic setting.");
            }
            OriginalClassicFrontendChecks.PreviewVisibility(profiles, "profiles-classic-loaded");
            Console.WriteLine("PASS classic profile clicks and a cold read from the modern shell.");
            container.Child = null;
        } finally {
            Shell.FrmMain = previous;
            Shell.WaitingMyMsgBox = queue;
            Motion.AniGroups = groups;
            last.SetValue(null, tick);
            if (saved) speed[""] = value!; else speed.TryRemove("", out _);
        }
    }
}
