// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using PCLLF.Agent.Core.Runtime;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    private static readonly string[] Efforts = ["自动", "低", "中", "高", "超高", "最高"];
    private static readonly string[] Approvals = ["请求批准", "帮我批准", "完全访问"];
    private static readonly string[] ApprovalIcons =
    [
        "M6 13 V6 Q7.5 4 9 6 V11 V3 Q10.5 1 12 3 V11 V4 Q13.5 2 15 4 V12 V7 Q16.5 5 18 7 V15 Q18 22 12 22 Q8 22 5 17 L2 12 Q2 9 6 13 Z",
        "M12 2 L21 6 V12 C21 17 17 20 12 22 C7 20 3 17 3 12 V6 Z M8 12 L11 15 L16 9",
        "M12 2 L21 6 V12 C21 17 17 20 12 22 C7 20 3 17 3 12 V6 Z M12 7 V13 M12 16 V16.4"
    ];

    private sealed partial class LivingView
    {
        private readonly TextBlock approvalText = SingleLine("", 12.5), modelText = SingleLine("", 12.5),
            effortText = SingleLine("", 12.5), usageText = SingleLine("", 11.5);
        private readonly Border approvalIcon = new(), brand = new();
        private readonly WrapPanel fileStrip = new();
        private readonly TextBlock archiveNotice = Hint("旧模型服务的对话仅供查看。新建对话后可继续提问。");
        private readonly Grid overlay = new() { Background = Brushes.Transparent, IsVisible = false, ClipToBounds = true };
        private readonly Avalonia.Controls.Shapes.Path usageArc = new() { StrokeThickness = 2.4, StrokeLineCap = PenLineCap.Round };
        private Button add = null!, approval = null!, models = null!, effort = null!, usage = null!, submit = null!;
        private Button? anchor;
        private bool centered;
        private Border? popup;
        private int Approval => Math.Clamp(Settings.AgentApproval, 0, 2);
        private int Effort => Math.Clamp(Settings.AgentEffort, 0, Efforts.Length - 1);
        private int Limit => Math.Clamp(Settings.AgentContext, 8192, 2_000_000);

        private Button Pill(string title, TextBlock text, Action invoke, Border? icon = null)
        {
            var b = host.Btn(title, invoke);
            var arrow = AgentIcon("M1 2L6 7L11 2", 10);
            arrow.Height = 6; arrow.Opacity = .8;
            b.Classes.Clear(); b.Classes.Add("segment");
            b.Content = icon == null ? Row(text, arrow) : Row(icon, text, arrow);
            b.Height = 30;
            b.Padding = new(7, 4);
            ToolTip.SetTip(b, title);
            AutomationProperties.SetName(b, title);
            return b;
        }

        private void BuildComposer()
        {
            draft.Classes.Add("search");
            draft.Background = Brushes.Transparent;
            draft.BorderThickness = default;
            draft.Padding = new(4, 2);
            draft.MinHeight = 32; draft.MaxHeight = 108;
            draft.TextWrapping = TextWrapping.Wrap;
            draft.AcceptsReturn = true;
            draft.FontSize = 14;
            AutomationProperties.SetName(draft, "询问 LivingAgent");
            ToolTip.SetTip(draft, "Enter 发送，Shift + Enter 换行。回复期间可追加问题。");
            draft.TextChanged += (_, _) => SyncSend();
            draft.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
                e.Handled = true;
                if (HasDraft) _ = host.Guard(Submit);
            }, RoutingStrategies.Tunnel);
            draft.AddHandler(InputElement.TextInputEvent, (_, e) =>
            {
                int i = draft.CaretIndex;
                if (e.Text != "@" || draft.SelectionStart != draft.SelectionEnd ||
                    i > 0 && !char.IsWhiteSpace(draft.Text![i - 1])) return;
                e.Handled = true;
                Dispatcher.UIThread.Post(() => _ = host.Guard(PickAttachments));
            }, RoutingStrategies.Tunnel);
            add = Circle(Plus, "添加文件等内容 (@)", QuickMenu);
            approval = Pill("批准模式", approvalText, ApprovalMenu, approvalIcon);
            models = Pill("选择模型", modelText, ModelMenu, brand);
            effort = Pill("推理强度", effortText, EffortMenu);
            var track = new Avalonia.Controls.Shapes.Ellipse { StrokeThickness = 2.4, Opacity = .24 };
            track.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, new DynamicResourceExtension("Ink"));
            usageArc.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, new DynamicResourceExtension("Ink"));
            var ring = new Grid { Width = 18, Height = 18, Children = { track, usageArc } };
            usage = host.Btn("上下文窗口", ContextMenu);
            usage.Classes.Clear(); usage.Classes.Add("segment");
            usage.Content = Row(ring, usageText);
            usage.HorizontalAlignment = HorizontalAlignment.Right;
            usage.Margin = new(2, 0);
            AutomationProperties.SetName(usage, "上下文窗口");
            submit = new Button { Classes = { "primary" }, Width = 32, Height = 32, Padding = default, CornerRadius = new(16) };
            submit.Click += (_, _) => _ = host.Guard(Submit);
            var toolbar = new Grid { ColumnDefinitions = new("Auto,Auto,*,Auto,Auto,Auto"), Margin = new(0, 10, 0, 0) };
            effort.Margin = new(0, 0, 6, 0);
            foreach (var button in new[] { add, approval, usage, models, effort, submit })
            {
                Grid.SetColumn(button, toolbar.Children.Count);
                toolbar.Children.Add(button);
            }
            void Fit()
            {
                double width = toolbar.Bounds.Width;
                approvalText.IsVisible = width >= 406;
                usageText.IsVisible = width >= 490;
                usage.Width = width >= 490 ? 72 : 30;
                usage.IsVisible = width >= 271;
                brand.IsVisible = width >= 420 && host.model != null;
                modelText.MaxWidth = Math.Clamp(width - (width < 406 ? 244 : width < 490 ? 320 : 362), 43, 190);
                models.Padding = approval.Padding = effort.Padding = new(width < 300 ? 3 : 7, 4);
            }
            toolbar.SizeChanged += (_, _) => Fit();
            var stack = Stack(archiveNotice, fileStrip, draft, toolbar);
            stack.Spacing = 0;
            composer.Child = stack;
            fileStrip.IsVisible = false;
            Sync();
        }

        private void Sync()
        {
            approvalText.Text = Approvals[Approval];
            approvalIcon.Child = AgentIcon(ApprovalIcons[Approval], 15);
            modelText.Text = host.model?.ModelId ?? "配置模型";
            brand.IsVisible = host.model != null && composer.Bounds.Width >= 446;
            brand.Child = ModelIcon(Settings.Endpoint, 14);
            ToolTip.SetTip(models, host.model == null ? "打开 LivingAgent 设置" : "选择模型 · " + modelText.Text);
            effortText.Text = Efforts[Effort];
            SyncSend();
        }

        private bool? showingStop;
        private int lastPercent = -1;
        private void SyncSend()
        {
            bool busy = response != null;
            bool stop = busy && !HasDraft;
            archiveNotice.IsVisible = current.Archived;
            draft.IsReadOnly = current.Archived || confirming;
            add.IsEnabled = !current.Archived && !confirming && !picking;
            submit.IsEnabled = !current.Archived && !confirming && !picking && (busy || HasDraft);
            newChat.IsEnabled = history.IsEnabled = !Busy;
            approval.IsEnabled = models.IsEnabled = effort.IsEnabled = !Busy && !current.Archived;
            draft.PlaceholderText = current.Archived ? "只读对话" :
                busy ? "回车加入队列，可调整待发顺序…" : "询问启动器、模组或游戏问题…";
            string tip = stop ? "停止生成" : busy ? "加入队列 (Enter)" : "发送 (Enter)";
            ToolTip.SetTip(submit, tip);
            AutomationProperties.SetName(submit, tip);
            if (showingStop != stop)
            {
                showingStop = stop;
                var path = AgentIcon(stop ? "F1 M0,0 H10 V10 H0 Z" : SendArrow, stop ? 11 : 14, 2);
                path.Bind(stop ? Avalonia.Controls.Shapes.Shape.FillProperty : Avalonia.Controls.Shapes.Shape.StrokeProperty,
                    new DynamicResourceExtension("Contrast"));
                submit.Content = path;
            }
            long total = Usage;
            int percent = Math.Clamp((int)(total * 100d / Limit), 0, 100);
            usageText.Text = (total > 0 ? "≈" : "") + percent + "%";
            if (percent != lastPercent)
            {
                lastPercent = percent;
                double a = Math.Min(.999, percent / 100d) * Math.PI * 2;
                usageArc.Data = percent == 0 ? null : Geometry.Parse(FormattableString.Invariant(
                    $"M9,1.2 A7.8,7.8 0 {(percent > 50 ? 1 : 0)} 1 {9 + Math.Sin(a) * 7.8},{9 - Math.Cos(a) * 7.8}"));
            }
            ToolTip.SetTip(usage, $"上下文窗口 · 预估 {total:N0} / {Limit:N0} tokens");
        }

        private void BuildOverlay()
        {
            SetRow(overlay, 1);
            Root.Children.Add(overlay);
            overlay.PointerPressed += (_, e) =>
            {
                if (e.Source == overlay) { e.Handled = true; Dismiss(); }
            };
            overlay.SizeChanged += (_, _) => PlaceMenu();
        }

        internal bool Dismiss(bool restoreFocus = true)
        {
            if (toolApproval != null)
            {
                toolApproval.Cancel();
                return true;
            }
            if (!overlay.IsVisible) return false;
            approvalRequest?.TrySetResult(false);
            previewWork?.Cancel();
            previewWork = null;
            overlay.IsVisible = false;
            overlay.Children.Clear();
            popup = null; anchor = null;
            if (restoreFocus && Vm.IsHome && Vm.Living && TopLevel.GetTopLevel(Root) is Window { IsActive: true })
                draft.Focus();
            return true;
        }

        private void PlaceMenu()
        {
            if (popup == null || anchor == null || overlay.Bounds.Width <= 0) return;
            double w = overlay.Bounds.Width, h = overlay.Bounds.Height;
            var pos = anchor.Parent is Visual parent ? parent.TranslatePoint(anchor.Bounds.Position, overlay) ?? default :
                anchor.TranslatePoint(default, overlay) ?? default;
            bool drawer = anchor == history;
            double above = pos.Y - 12, below = h - pos.Y - anchor.Bounds.Height - 12;
            popup.MaxWidth = Math.Max(0, w - 12);
            popup.MaxHeight = Math.Max(0, centered ? h - 20 : drawer ? Math.Min(440, h - 12) : Math.Max(above, below));
            popup.Measure(new(w, h));
            var size = popup.DesiredSize;
            double x = centered ? (w - size.Width) / 2 : drawer ? w - size.Width - 10 : anchor == add || anchor == approval ? pos.X :
                pos.X + anchor.Bounds.Width - size.Width;
            double y = centered ? (h - size.Height) / 2 : drawer ? 0 : above >= size.Height - .5 || above >= below ?
                pos.Y - size.Height - 6 : pos.Y + anchor.Bounds.Height + 6;
            if (popup.RenderTransform is not TranslateTransform shift)
                popup.RenderTransform = shift = new TranslateTransform();
            shift.X = Math.Clamp(x, 6, Math.Max(6, w - size.Width - 6));
            shift.Y = Math.Clamp(y, 0, Math.Max(0, h - size.Height - 6));
        }

        private void ShowMenu(Button target, int width, StackPanel contents, bool center = false)
        {
            bool same = target == anchor;
            Dismiss();
            if (same) return;
            anchor = target;
            centered = center;
            contents.Spacing = 2;
            var view = Scroll(contents);
            host.SmoothScroll(view, Vm.Lifetime.Token);
            popup = Surface(view, "Sheet", 14);
            popup.Padding = center ? new(14, 10, 14, 14) : new(7);
            popup.Width = width;
            popup.HorizontalAlignment = HorizontalAlignment.Left;
            popup.VerticalAlignment = VerticalAlignment.Top;
            overlay.Children.Add(popup);
            overlay.IsVisible = true;
            PlaceMenu();
            var panel = popup;
            if (Settings.Motion && Settings.VisualMode != 2)
            {
                var pose = new Pose(view);
                view.RenderTransformOrigin = new RelativePoint(target == history ? 1 : .5, target == history ? 0 : .5, RelativeUnit.Relative);
                var motion = new Motion(panel, 0, .22, .9, t =>
                {
                    panel.Opacity = Motion.Unit(t);
                    pose.Apply(1, target == history ? 8 * (t - 1) : 0, .97 + .03 * t);
                });
                motion.To(0, true);
                motion.To(1);
            }
            Dispatcher.UIThread.Post(() => { if (panel == popup) PlaceMenu(); }, DispatcherPriority.Loaded);
        }

        private static TextBlock MenuLabel(string text)
        {
            var label = Hint(text);
            label.Margin = new(9, 5);
            return label;
        }

        private Button Option(string text, string glyph, Action invoke, bool chosen = false, string? note = null)
        {
            var b = host.Btn(text, () => { Dismiss(); invoke(); });
            b.Classes.Clear(); b.Classes.Add("row");
            b.Padding = new(10, 7);
            b.MinHeight = 32;
            var caption = Stack(Text(text, 13.5, chosen));
            caption.Spacing = 2;
            if (note != null)
            {
                var hint = Hint(note);
                hint.FontSize = 11.5;
                caption.Children.Add(hint);
            }
            var grid = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 6 };
            if (glyph.Length > 0) grid.Children.Add(AgentIcon(glyph, 15));
            Grid.SetColumn(caption, 1);
            grid.Children.Add(caption);
            if (chosen)
            {
                b.Bind(Button.BackgroundProperty, new DynamicResourceExtension("Picked"));
                var check = AgentIcon("M3,8.5 L6.8,12.2 L14,4", 12);
                Grid.SetColumn(check, 2);
                grid.Children.Add(check);
            }
            b.Content = grid;
            AutomationProperties.SetName(b, text + (chosen ? "，已选择" : ""));
            return b;
        }

        private void QuickMenu()
        {
            var menu = Stack(MenuLabel("快捷操作"), Option("添加文件等内容    @", Folder, () => _ = host.Guard(PickAttachments)));
            if (Settings.AgentInspectionEnabled)
                menu.Children.Add(Option("本地检查…", Suggestions[0].Icon, InspectionMenu));
            if (Settings.AgentSkills)
                menu.Children.Add(Option("排错技能…", Icon(Route.Agent), () => _ = host.Guard(SkillMenu)));
            foreach (var s in Suggestions) menu.Children.Add(Option(s.Command, s.Icon, () => Insert(s.Prompt)));
            menu.Children.Add(Option("新建对话", Plus, NewChat));
            menu.Children.Add(Option("打开 LivingAgent 设置…", Icon(Route.GameOptions), () => host.Go(Route.Agent)));
            ShowMenu(add, 256, menu);
        }

        private void Insert(string prompt)
        {
            if (current.Archived || confirming) return;
            draft.Text = string.IsNullOrWhiteSpace(draft.Text) ? prompt : draft.Text + Environment.NewLine + prompt;
            draft.CaretIndex = draft.Text.Length;
            draft.Focus();
        }

        private void ApprovalMenu()
        {
            var menu = Stack(MenuLabel("如何批准 LivingAgent 的操作？"));
            string[] notes = ["发送所选附件前请求确认", "文本附件直接发送，图片仍需确认", "允许直接发送你手动添加的附件"];
            for (int i = 0; i < 3; i++)
            {
                int index = i;
                menu.Children.Add(Option(Approvals[i], ApprovalIcons[i], () => _ = host.Guard(async () =>
                {
                    if (index == 2 && Approval != 2 && !await Vm.Confirm("完全访问", "以后发送手动选择的附件时将不再逐次确认。此选择会保存。此预览版不会自动读取目录或运行命令。")) return;
                    if (Busy || current.Archived || !Vm.IsHome || !Vm.Living) return;
                    foreach (var thread in threads.Append(current)) thread.AllowFiles = false;
                    int old = Settings.AgentApproval;
                    Settings.AgentApproval = index;
                    if (!Vm.TrySave()) Settings.AgentApproval = old;
                    Sync();
                }), i == Approval, notes[i]));
            }
            menu.Children.Add(MenuLabel("批准模式仅适用于手动添加的附件。模型请求的本地检查始终逐次确认。"));
            ShowMenu(approval, 320, menu);
        }

        private void EffortMenu()
        {
            var menu = Stack(MenuLabel("推理强度"));
            foreach (var value in Enum.GetValues<AgentReasoningEffortLevel>())
            {
                var label = (int)value == 0 ? "自动（模型默认）" : $"{Efforts[(int)value]}  ·  {value}";
                menu.Children.Add(Option(label, "", () =>
                {
                    if (Busy || current.Archived || Effort == (int)value) return;
                    int old = Settings.AgentEffort;
                    Settings.AgentEffort = (int)value;
                    if (!Vm.TrySave()) Settings.AgentEffort = old;
                    Sync();
                }, (int)value == Effort));
            }
            ShowMenu(effort, 236, menu);
        }

        private void ModelMenu()
        {
            if (host.model is not { } config) { host.Go(Route.Agent); return; }
            var filter = Edit("搜索模型");
            var list = Stack();
            list.Spacing = 2;
            void Update()
            {
                list.Children.Clear();
                foreach (var id in host.knownModels.Prepend(config.ModelId).Distinct()
                    .Where(x => x.Contains(filter.Text?.Trim() ?? "", StringComparison.OrdinalIgnoreCase)).Take(50))
                {
                    list.Children.Add(Option(id, "", () =>
                    {
                        if (Busy || current.Archived || host.model != config || id == config.ModelId) return;
                        string old = Settings.Model;
                        Settings.Model = id;
                        if (!Vm.TrySave()) { Settings.Model = old; return; }
                        host.model = new AgentProviderConfig { ModelId = id, Kind = config.Kind,
                            ApiKey = config.ApiKey, BaseUrl = config.BaseUrl, MaxContextWindowTokens = Limit };
                        Sync();
                    }, id == config.ModelId));
                }
                if (list.Children.Count == 0) list.Children.Add(MenuLabel("没有匹配的模型"));
                PlaceMenu();
            }
            filter.TextChanged += (_, _) => Update();
            Update();
            ShowMenu(models, 302, Stack(MenuLabel("选择模型"), filter, list, Divider(),
                Option("接口设置", Icon(Route.GameOptions), () => { host.agentTab = 0; host.Go(Route.Agent); })));
            Dispatcher.UIThread.Post(() =>
            {
                if (anchor == models && overlay.IsVisible) filter.Focus();
            }, DispatcherPriority.Loaded);
        }

        private void ContextMenu()
        {
            var bar = new ProgressBar { Minimum = 0, Maximum = Limit, Value = Math.Min(Usage, Limit), Height = 6, Margin = new(8) };
            ShowMenu(usage, 312, Stack(MenuLabel("上下文窗口"), MenuLabel($"预估 {Usage:N0} / {Limit:N0} tokens"), bar,
                Pair(MenuLabel("自定义指令"), MenuLabel(Estimate(Settings.AgentInstructions).ToString("N0"))),
                Pair(MenuLabel("对话消息"), MenuLabel(UsedTokens.ToString("N0"))),
                Pair(MenuLabel("待发送草稿与队列"), MenuLabel((DraftTokens + WaitingTokens).ToString("N0"))),
                Pair(MenuLabel("可用空间"), MenuLabel(Math.Max(0, Limit - Usage).ToString("N0"))), Divider(),
                Option("调整上下文窗口", Icon(Route.GameOptions), () => { host.agentTab = 1; host.Go(Route.Agent); })));
        }
    }
}
