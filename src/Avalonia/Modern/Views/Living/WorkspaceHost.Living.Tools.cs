// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    private static string SkillDirectory => Path.Combine(DesktopPaths.Data, "skills");

    private static Task<IReadOnlyList<AgentSkillSummary>> FindSkills(CancellationToken ct) =>
        Task.Run(() => PclAgentSkillsCatalog.DiscoverSkillsSummaryAsync([SkillDirectory], cancellationToken: ct), ct);

    private sealed partial class LivingView
    {
        private CancellationTokenSource? previewWork;

        private void InspectionMenu()
        {
            if (Vm.Selected is not { HasDataDirectory: true })
            {
                ShowMenu(add, 310, Stack(MenuLabel("请先选择要检查的游戏实例。"),
                    Option("选择实例", AccountGrid, () => host.Go(Route.Instances))));
                return;
            }
            var menu = Stack(MenuLabel("本地检查  ·  " + Vm.Selected.Id));
            foreach (var kind in Enum.GetValues<InspectionKind>())
            {
                var item = Suggestions[(int)kind];
                menu.Children.Add(Option(item.Title, item.Icon, () => _ = host.Guard(() => Inspect(kind)), note: kind switch
                {
                    InspectionKind.Errors => "最近的崩溃报告和 latest.log 中的错误行",
                    InspectionKind.Mods => "检查启用状态、文件名和模组依赖",
                    _ => "查看常用目录和项目数量"
                }));
            }
            menu.Children.Add(MenuLabel("只在本机读取，你可以预览和编辑结果。"));
            ShowMenu(add, 346, menu);
        }

        private async Task Inspect(InspectionKind kind)
        {
            if (Vm.Selected is not { HasDataDirectory: true } game || !Settings.AgentInspectionEnabled || current.Archived) return;
            var item = Suggestions[(int)kind];
            await ReadPreview(item.Title + ".txt", item.Prompt, game,
                ct => Task.Run(() => AgentInspection.Inspect(game, kind, ct), ct));
        }

        private async Task SkillMenu()
        {
            if (!Settings.AgentSkills) return;
            ShowMenu(add, 320, Stack(MenuLabel("正在读取技能…")));
            var progress = popup;
            using var work = CancellationTokenSource.CreateLinkedTokenSource(Vm.Lifetime.Token);
            previewWork = work;
            try
            {
                var list = await FindSkills(work.Token);
                if (work.IsCancellationRequested || popup != progress || !Vm.IsHome || !Vm.Living || !Settings.AgentSkills) return;
                var menu = Stack(MenuLabel("排错技能"));
                foreach (var skill in list)
                {
                    string title = skill.IsBuiltIn ? skill.Name switch
                    {
                        "mc-crash-diagnosis" => "Minecraft 崩溃诊断",
                        "mc-mod-shader-conflict" => "模组与光影冲突",
                        "mc-performance-tuning" => "性能调优",
                        _ => skill.Name
                    } : skill.Name;
                    menu.Children.Add(Option(title, Icon(Route.Agent), () => _ = host.Guard(() => LoadSkill(skill)),
                        note: skill.IsBuiltIn ? "内置 · " + skill.Name : skill.Description));
                }
                menu.Children.Add(Option("管理技能…", Icon(Route.GameOptions), () => { host.agentTab = 3; host.Go(Route.Agent); }));
                previewWork = null;
                Dismiss();
                ShowMenu(add, 338, menu);
            }
            catch (OperationCanceledException) when (work.IsCancellationRequested) { }
            finally { if (popup == progress) Dismiss(); }
        }

        private Task LoadSkill(AgentSkillSummary skill) =>
            ReadPreview(skill.Name + ".md", "请参考所附指南，依据对话中的证据分析问题。缺少信息时请先询问。", null,
                async ct =>
                {
                    if (skill.IsBuiltIn) return await AgentLocalTools.BuiltInSkill(skill.Name, ct);
                    var path = LibraryFiles.Child(SkillDirectory, LibraryFiles.Leaf(skill.Name) + "/SKILL.md");
                    AgentAttachment.ValidateSource(path);
                    await using var input = File.OpenRead(path);
                    return (await AgentAttachment.ReadAsync("SKILL.md", input, ct)).Text!;
                });

        private async Task ReadPreview(string name, string prompt, Instance? game, Func<CancellationToken, Task<string>> read)
        {
            var owner = current;
            bool Available() => owner == current && Vm.IsHome && Vm.Living && !current.Archived && Settings.AgentEnabled &&
                (game == null ? Settings.AgentSkills : ReferenceEquals(Vm.Selected, game) && Settings.AgentInspectionEnabled);
            if (!Available()) return;
            using var work = CancellationTokenSource.CreateLinkedTokenSource(Vm.Lifetime.Token);
            ShowMenu(add, 330, Stack(Pair(MenuLabel("正在读取…"), host.Btn("取消", () => Dismiss()))));
            previewWork = work;
            var progress = popup;
            try
            {
                var content = await read(work.Token);
                if (work.IsCancellationRequested || !Available() || popup != progress) return;
                previewWork = null;
                Dismiss();
                Preview(name, content, prompt, game);
            }
            catch (Exception) when (work.IsCancellationRequested) { }
            catch (Exception)
            {
                if (popup != progress || !Available()) return;
                Dismiss();
                ShowMenu(add, 364, Stack(MenuLabel("无法读取本地预览。请检查文件是否存在、可读且未被占用。"),
                    Row(host.Btn("取消", () => Dismiss()), host.AsyncBtn("重试", () =>
                    {
                        Dismiss();
                        return ReadPreview(name, prompt, game, read);
                    }))));
            }
            finally { if (popup == progress) Dismiss(); }
        }

        private void Preview(string name, string source, string prompt, Instance? game)
        {
            bool skill = game == null;
            // Bind only the reviewed text to the request. Never re-open the file on send.
            var owner = current;
            var review = Edit("", source);
            review.AcceptsReturn = true;
            review.TextWrapping = TextWrapping.Wrap;
            review.FontSize = 12;
            review.Height = Math.Clamp(stage.Bounds.Height - 176, 110, 220);
            review.VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Top;
            Avalonia.Automation.AutomationProperties.SetName(review, name + " · 本地预览");
            var size = Hint("");
            var attach = host.Btn("加入草稿", () => {
                if (owner != current || current.Archived || !Settings.AgentFiles || !Vm.IsHome || !Vm.Living ||
                    !(skill ? Settings.AgentSkills : Settings.AgentInspectionEnabled && ReferenceEquals(game, Vm.Selected))) return;
                if (files.Count >= 4) throw new IOException("每条消息最多添加四个附件。");
                var text = review.Text?.Trim() ?? "";
                if (text.Length == 0 || System.Text.Encoding.UTF8.GetByteCount(text) > 128 * 1024)
                    throw new IOException("请保留 128 KiB 以内的非空文本。");
                files.Add(new AgentAttachment(name, text, null, null));
                RefreshFiles();
                if (string.IsNullOrWhiteSpace(draft.Text)) Insert(prompt);
                else if (skill) Insert("请参考附件 " + name + "，只根据已提供的资料回答。");
                Dismiss();
            }, true);
            void UpdateSize()
            {
                int bytes = System.Text.Encoding.UTF8.GetByteCount(review.Text?.Trim() ?? "");
                size.Text = $"{bytes / 1024d:N1} / 128 KiB";
                attach.IsEnabled = Settings.AgentFiles && bytes is > 0 and <= 131072;
            }
            review.TextChanged += (_, _) => UpdateSize();
            UpdateSize();
            var controls = Pair(host.AsyncBtn("复制", () => host.Copy(review.Text ?? "")), Row(host.Btn("取消", () => Dismiss()), attach));
            controls.Margin = new Thickness(0, 6, 0, 0);
            ShowMenu(add, 448, Stack(Pair(MenuLabel(name + "  ·  本地预览"), size), review, MenuLabel(!Settings.AgentFiles ?
                "添加前请在工具设置中开启文件附件。" : skill ? "只会将以上文字加入附件，请确认指南来源可信。" : "发送前请检查并删去敏感信息。"), controls), center: true);
        }
    }
}
