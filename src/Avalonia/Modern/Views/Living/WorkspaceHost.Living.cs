// SPDX-License-Identifier: MPL-2.0
// Layout and spring poses follow GlassHomePage and GlassAgentChatView.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    private LivingView? livingView;
    private AgentProviderConfig? model;
    private string[] knownModels = [];

    internal void StopLiving() => livingView?.Stop();

    public Control CreateLivingPanel() => (livingView ??= new LivingView(this)).Root;
    internal void RefreshLivingBackdrop() => livingView?.RefreshBackdrop();
    internal void PresentLiving(bool visible)
    {
        if (visible) livingView?.Present();
        else livingView?.Dismiss();
    }

    private static Avalonia.Controls.Shapes.Path AgentIcon(string path, double size, double weight = 1.5)
    {
        var icon = Glyph(path);
        icon.Margin = default;
        if (icon.StrokeThickness > 0) icon.StrokeThickness = weight;
        FitGlyph(icon, size);
        return icon;
    }

    private static Image Persona(string name, double height)
    {
        var image = new Image { Source = LivingPersona.Art(name), Height = height, Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        return image;
    }

    private sealed partial class LivingView
    {
        private const string Plus = "M12,5 V19 M5,12 H19";
        private const string SendArrow = "M12,18 V6 M6.5,11.5 L12,6 L17.5,11.5";
        private const string Folder = "M2,6 Q2,4 4,4 H9 L12,7 H20 Q22,7 22,9 V18 Q22,20 20,20 H4 Q2,20 2,18 Z M2,10 H22";
        private const string Cross = "M5 5L19 19M19 5L5 19";
        private static readonly (string Title, string Command, string Icon, string Prompt)[] Suggestions =
        [
            ("分析报错", "分析当前实例最近报错", "M3,4 H21 V20 H3 Z M6,12 H9 L11,8 L14,16 L16,12 H18",
                "帮我分析当前实例最近的报错日志，给出原因和修复步骤。"),
            ("检查模组", "检查当前实例的模组与配置", "M12,2 L21,7 V17 L12,22 L3,17 V7 Z M3,7 L12,12 L21,7 M12,12 V22 M7.5,4.5 L16.5,9.5",
                "检查当前实例的模组和配置，看看有没有冲突或异常。"),
            ("查看目录", "查看已登记的工作区目录", Folder, "列出当前可以访问的启动器目录和游戏目录。")
        ];

        private readonly WorkspaceLayout host;
        private Workbench Vm => host.vm;
        private WorkspaceData Settings => host.Data;
        internal Grid Root { get; } = new() { RowDefinitions = new("36,*"), RowSpacing = 12 };
        private readonly Grid stage = new() { MaxWidth = 740, Margin = new(12, 0, 12, 6) };
        private readonly Grid stream = new() { RowDefinitions = new("*,Auto,Auto"), IsVisible = false };
        private readonly StackPanel messages = Stack();
        private readonly StackPanel queueRows = Stack();
        private readonly Border spacer = new() { Height = 108, IsHitTestVisible = false };
        private readonly ScrollViewer scroll;
        private readonly TextBox draft = Edit("询问启动器、模组或游戏问题…");
        private readonly GlassPanel composer = new() { MaxWidth = 700, CornerRadius = new(20), Margin = new(0, 0, 0, 4),
            Padding = new(14, 12, 12, 10), VerticalAlignment = VerticalAlignment.Bottom };
        private readonly StackPanel suggestions = Row();
        private readonly Grid hero = new() { HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom, RenderTransformOrigin = new(.5, 1, RelativeUnit.Relative) };
        private readonly Image peek = Persona("Peek", 118);
        private readonly Image thinking = Persona("Thinking", 98);
        private readonly TextBlock speech = SingleLine(LivingPersona.DefaultGreeting, 14.5, true);
        private readonly Grid bubble = new() { HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Bottom, RenderTransformOrigin = new(.04, .96, RelativeUnit.Relative) };
        private readonly Border dot1 = Dot(8.5, 5.5, 4.5), dot2 = Dot(4.5, 0, 0);
        private readonly GlassPanel heading, talk;
        private readonly Pose composerPose, suggestionsPose, headingPose, heroPose, peekPose, bubblePose, thinkingPose;
        private readonly Motion slide, entrance, poke, thinkingMotion;
        private readonly DispatcherTimer calm = new() { Interval = TimeSpan.FromSeconds(10) };
        private int pokes;
        private bool angry;
        private double progress, rise = 1, reaction = 1, think, speechX, speechY;
        private readonly Button newChat, history;

        internal LivingView(WorkspaceLayout host)
        {
            this.host = host;
            newChat = Circle(Plus, "新建对话", NewChat);
            history = Circle("M4,5 H20 A1.5,1.5 0 0 1 21.5,6.5 V17.5 A1.5,1.5 0 0 1 20,19 H4 A1.5,1.5 0 0 1 2.5,17.5 V6.5 A1.5,1.5 0 0 1 4,5 Z M15,5 V19", "聊天记录", History);
            newChat.Margin = new Thickness(0, 0, 2, 0);
            newChat.Classes.Add("livingNewChat");
            history.Classes.Add("livingHistory");
            var strip = Row(newChat, history);
            strip.Spacing = 0;
            Root.Children.Add(new GlassPanel { Child = strip, Padding = new(3, 2), CornerRadius = new(18),
                Margin = new(0, 0, 12, 0), HorizontalAlignment = HorizontalAlignment.Right });
            SetRow(stage, 1);
            Root.Children.Add(stage);
            messages.VerticalAlignment = VerticalAlignment.Top;
            messages.Spacing = 0;
            messages.Margin = new(2, 8, 6, 14);
            scroll = Scroll(messages);
            FadeScrollEdges(scroll);
            host.SmoothScroll(scroll, Vm.Lifetime.Token);
            stream.Children.Add(scroll);
            queueRows.Spacing = 0;
            var queueView = Scroll(queueRows);
            queueView.MaxHeight = 126;
            queueView.Margin = new(0, 0, 4, 0);
            SetRow(queueView, 1); SetRow(spacer, 2);
            stream.Children.Add(queueView); stream.Children.Add(spacer);
            stage.Children.Add(stream);
            var title = Row(AgentIcon(Icon(Route.Agent), 24), Text("想让我帮你做什么？", 23, true));
            title.Spacing = 12;
            heading = new GlassPanel { Child = title, CornerRadius = new(18), Padding = new(18, 8, 12, 10),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
            headingPose = new Pose(heading);
            stage.Children.Add(heading);

            talk = new GlassPanel { Child = speech, CornerRadius = new(18, 18, 18, 5),
                Margin = new(14, 0, 0, 12), Padding = new(15, 7), VerticalAlignment = VerticalAlignment.Bottom };
            bubble.Children.Add(dot2); bubble.Children.Add(dot1); bubble.Children.Add(talk);
            peek.Cursor = new Cursor(StandardCursorType.Hand);
            peek.RenderTransformOrigin = new(.5, 1, RelativeUnit.Relative);
            peek.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(peek).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                Poke();
            };
            calm.Tick += (_, _) => ResetMood(true);
            hero.Children.Add(new Border { Child = peek, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Bottom });
            hero.Children.Add(bubble);
            stage.Children.Add(hero);
            peekPose = new Pose(peek); heroPose = new Pose(hero); bubblePose = new Pose(bubble);
            var buddy = new Border { Child = thinking, Margin = new(0, 0, 18, 0), ClipToBounds = true,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
            var thinkingLayer = new Grid { MaxWidth = 700, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Bottom, Children = { buddy } };
            thinking.RenderTransform = new TranslateTransform();
            thinkingPose = new Pose(thinkingLayer);
            stage.Children.Add(thinkingLayer);
            composerPose = new Pose(composer);
            stage.Children.Add(composer);
            suggestions.HorizontalAlignment = HorizontalAlignment.Center;
            suggestions.VerticalAlignment = VerticalAlignment.Bottom;
            suggestions.Spacing = 8;
            foreach (var item in Suggestions)
            {
                var button = host.Btn(item.Title, () => Insert(item.Prompt));
                button.Content = Row(AgentIcon(item.Icon, 15), Text(item.Title, 13));
                button.Height = 34;
                button.MinHeight = 0;
                button.Padding = new(10, 5);
                button.Bind(Button.BackgroundProperty, new DynamicResourceExtension("Sheet"));
                ToolTip.SetTip(button, item.Prompt);
                suggestions.Children.Add(button);
            }
            suggestionsPose = new Pose(suggestions);
            stage.Children.Add(suggestions);
            slide = new Motion(stage, 0, .33, 1, t => { progress = Motion.Unit(t); Position(); });
            entrance = new Motion(hero, 1, .46, .72, t => { rise = t; Face(); });
            poke = new Motion(hero, 1, .30, .64, t => { reaction = t; Face(); });
            thinkingMotion = new Motion(stage, 0, .38, .86, t => { think = t; Position(); });
            BuildComposer();
            BuildOverlay();
            stage.SizeChanged += (_, _) => Position();
            composer.SizeChanged += (_, _) => Position();
            bubble.SizeChanged += (_, _) => Position();
            Window? window = null;
            void Deactivate(object? sender, EventArgs e) => Dismiss(restoreFocus: false);
            Root.AttachedToVisualTree += (_, _) =>
            {
                window = TopLevel.GetTopLevel(Root) as Window;
                if (window != null) window.Deactivated += Deactivate;
            };
            Root.DetachedFromVisualTree += (_, _) =>
            {
                if (window != null) window.Deactivated -= Deactivate;
                window = null;
                Dismiss(restoreFocus: false);
                calm.Stop();
            };
            Root.Loaded += (_, _) => { Position(); Present(); };
        }

        private static void SetRow(Control c, int row) => Grid.SetRow(c, row);
        private static Border Dot(double d, double x, double y) => new() { Width = d, Height = d, CornerRadius = new(d),
            Background = Brushes.WhiteSmoke, Opacity = .9, Margin = new(x, 0, 0, y), HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom };

        private Button Circle(string glyph, string label, Action command)
        {
            var b = host.Symbol(glyph, label, command);
            b.Content = AgentIcon(glyph, 14.5, 1.65);
            b.Width = b.Height = 30;
            b.CornerRadius = new(15);
            return b;
        }

        internal void Present()
        {
            Sync();
            flushVisibleResponse?.Invoke();
            Position();
            if (current.Replies.Count == 0)
            {
                ResetMood(false);
                entrance.To(0, true);
                entrance.To(1, !Settings.Motion);
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (Vm.IsHome && Vm.Living && !overlay.IsVisible && TopLevel.GetTopLevel(Root) is Window { IsActive: true })
                    draft.Focus();
            }, DispatcherPriority.Loaded);
        }

        private void Position()
        {
            var w = stage.Bounds.Width;
            if (w <= 0) return;
            double t = progress;
            double h = Math.Max(composer.Bounds.Height, 88);
            spacer.Height = h + 12;
            double space = Math.Max(0, stage.Bounds.Height - h - 4);
            bool showHeading = space >= 88 && w >= 300;
            bool showSuggestions = space >= 158 && w >= 352;
            double lift = -.5 * space + (showSuggestions ? 8 : showHeading ? 32 : 0);
            double fade = Motion.Unit(1 - t * 2.6), top = lift * (1 - t) - h - 3.1;
            composerPose.Offset.Y = lift * (1 - t);
            heading.IsVisible = !Settings.AgentPersona && showHeading && fade > .01;
            headingPose.Apply(fade, lift - h - 22 - 16 * t, 1 - .04 * t);
            suggestions.IsVisible = showSuggestions && fade > .01 && !current.Archived;
            suggestions.IsHitTestVisible = current.Replies.Count == 0;
            suggestionsPose.Apply(fade, lift + 48 + 8 * t);
            stream.Opacity = Motion.Unit((t - .34) / .66);
            stream.IsVisible = stream.Opacity > .01 || current.Replies.Count > 0;
            stream.IsHitTestVisible = current.Replies.Count > 0;
            hero.IsVisible = Settings.AgentPersona && showHeading && fade > .01;
            hero.IsHitTestVisible = fade > .5 && current.Replies.Count == 0;
            double above = Math.Max(0, space + lift);
            peek.Height = Math.Clamp(above - 32, 62, 126);
            double peekWidth = peek.Height * LivingPersona.Art("Peek").Size.AspectRatio;
            speech.MaxWidth = Math.Max(80, w - 68);
            double bw = bubble.Bounds.Width > 0 ? bubble.Bounds.Width : 220;
            double half = w / 2 - 12;
            double desired = peekWidth * .24 + bw * .5;
            double overflow = Math.Max(0, desired + bw * .5 - half);
            double shift = Math.Min(overflow, Math.Max(0, half - peekWidth * .5));
            speechX = desired - (overflow - shift);
            speechY = -Math.Min(peek.Height * .64 + Math.Min((overflow - shift) * .4, 24), Math.Max(peek.Height * .44, above - 54));
            heroPose.Offset.X = -shift;
            heroPose.Apply(fade, top - 10 * t, 1 - .04 * t);
            Face(sample: false);
            thinking.Height = Math.Clamp(space * .24, 76, 108);
            thinkingPose.Element.IsVisible = Settings.AgentPersona && think > .01 && w >= 340 && stage.Bounds.Height >= 220;
            thinkingPose.Apply(think * 1.4, top);
            ((TranslateTransform)thinking.RenderTransform!).Y = (1 - Motion.Unit(think)) * thinking.Height;
            RefreshBackdrop();
            if (overlay.IsVisible) PlaceMenu();
        }

        internal void RefreshBackdrop()
        {
            composer.SampleBackdrop();
            if (talk.IsVisible && hero.IsVisible) talk.SampleBackdrop();
            if (heading.IsVisible) heading.SampleBackdrop();
        }

        private void Face(bool sample = true)
        {
            var p = Motion.Unit(reaction);
            var wave = Math.Sin(p * Math.PI) * (angry ? .055 : .04);
            peekPose.Offset.Y = Math.Max(0, (1 - rise) * peek.Height);
            peekPose.Scale.ScaleX = 1 + wave; peekPose.Scale.ScaleY = 1 - wave;
            peekPose.Offset.X = angry ? Math.Sin(p * 4 * Math.PI) * (1 - p) * 3.2 : 0;
            dot2.Opacity = Motion.Unit((rise - .14) / .34);
            dot1.Opacity = Motion.Unit((rise - .22) / .36);
            talk.Opacity = Motion.Unit((rise - .26) / .74);
            bubblePose.Offset.X = speechX - (1 - talk.Opacity) * 8;
            bubblePose.Apply(1, speechY + (1 - talk.Opacity) * 10, (.78 + .22 * talk.Opacity) * (.88 + .12 * reaction));
            if (sample && hero.IsVisible) talk.SampleBackdrop();
        }

        private void Poke()
        {
            angry = Random.Shared.NextDouble() < (++pokes switch { < 3 => 0, 3 => .35, 4 => .5, 5 => .65, _ => .75 });
            peek.Source = LivingPersona.Art(angry ? "PeekAngry" : "PeekPout");
            speech.Text = angry ? LivingPersona.NextAngryLine() : LivingPersona.NextPoutLine();
            calm.Stop(); calm.Start();
            poke.To(0, true); poke.To(1, !Settings.Motion);
        }

        private void ResetMood(bool pop)
        {
            calm.Stop(); pokes = 0; angry = false;
            peek.Source = LivingPersona.Art("Peek");
            speech.Text = LivingPersona.DefaultGreeting;
            if (pop) poke.To(0, true);
            poke.To(1, !pop || !Settings.Motion);
        }
    }
}
