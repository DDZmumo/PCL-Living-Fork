// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private static string SkillDirectory => Path.Combine(DesktopPaths.Data, "skills");

    private static Task<IReadOnlyList<AgentSkillSummary>> FindSkills(CancellationToken ct) =>
        Task.Run(() => PclAgentSkillsCatalog.DiscoverSkillsSummaryAsync([SkillDirectory], cancellationToken: ct), ct);

    private sealed partial class LivingView
    {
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
            ShowMenu(add, 330, Stack(MenuLabel("正在检查 " + game.Id + "…")));
            var progress = popup;
            var ct = Vm.Lifetime.Token;
            try
            {
                var result = await Task.Run(() => AgentInspection.Inspect(game, kind, ct), ct);
                if (popup != progress || !ReferenceEquals(Vm.Selected, game) || !Vm.IsHome || !Vm.Living ||
                    !Settings.AgentInspectionEnabled || current.Archived) return;
                Dismiss();
                Preview(item.Title + ".txt", result, item.Prompt, false);
            }
            finally { if (popup == progress) Dismiss(); }
        }

        private async Task SkillMenu()
        {
            if (!Settings.AgentSkills) return;
            ShowMenu(add, 320, Stack(MenuLabel("正在读取技能…")));
            var progress = popup;
            try
            {
                var list = await FindSkills(Vm.Lifetime.Token);
                if (popup != progress || !Vm.IsHome || !Vm.Living) return;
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
                Dismiss();
                ShowMenu(add, 338, menu);
            }
            finally { if (popup == progress) Dismiss(); }
        }

        private async Task LoadSkill(AgentSkillSummary skill)
        {
            var owner = current;
            string content;
            if (skill.IsBuiltIn)
            {
                var guide = PclAgentSkillsCatalog.CreateBuiltInSkills().First(s => s.Frontmatter.Name == skill.Name);
                content = await guide.GetContentAsync(Vm.Lifetime.Token);
                // The shared catalogue wraps built-ins in metadata. Never treat
                // custom Markdown or model replies as executable markup.
                int start = content.IndexOf("<instructions>", StringComparison.Ordinal);
                int end = content.LastIndexOf("</instructions>", StringComparison.Ordinal);
                if (start >= 0 && end > start + 14) content = content[(start + 14)..end].Trim();
            }
            else
            {
                var path = LibraryFiles.Child(SkillDirectory, LibraryFiles.Leaf(skill.Name) + "/SKILL.md");
                await using var input = File.OpenRead(path);
                content = (await AgentAttachment.ReadAsync("SKILL.md", input, Vm.Lifetime.Token)).Text!;
            }
            if (current == owner && Vm.IsHome && Vm.Living && Settings.AgentSkills)
                Preview(skill.Name + ".md", content, "请参考所附指南，依据对话中的证据分析问题。没有可调用的本地工具，缺少信息时请先询问。", true);
        }

        private void Preview(string name, string source, string prompt, bool skill)
        {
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
                    !(skill ? Settings.AgentSkills : Settings.AgentInspectionEnabled)) return;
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
