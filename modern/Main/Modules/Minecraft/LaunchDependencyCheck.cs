// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Inspector = PCL.ModDependencyInspector;
using PCLCS;

namespace PCL
{

    // 原静态入口保持；实际会话去重、指纹与已禁用前置启用规划使用同一 C# 服务。
    internal sealed class LaunchDependencyCheck
    {
        internal static void SettingsChanged()
        {
            ModDependencyAutoFill.Service.SettingsChanged();
        }
        internal static string Fingerprint(Inspector.InspectionReport Report)
        {
            return ModDependencyAutoFill.Service.Fingerprint(Report);
        }
        internal static bool WasAccepted(string Folder, Inspector.InspectionReport Report)
        {
            return ModDependencyAutoFill.Service.WasAccepted(Folder, Report);
        }
        internal static void Accept(string Folder, Inspector.InspectionReport Report)
        {
            ModDependencyAutoFill.Service.Accept(Folder, Report);
        }

        internal static LegacyLaunchDependencyReport ForInstance(ModMinecraft.McInstance instance, LegacyLaunchDependencyReport report)
        {
            if (report.HasErrors && report.Source is Inspector.InspectionReport findings)
                report.OpenDiagnosis = () => OpenAfterCancellation(instance, findings);
            return report;
        }

        // Keep the three existing results intact. The extra action must always abort this launch,
        // never apply the regular plan, remember "launch anyway", or open the mod manager.
        internal static int Confirm(LegacyLaunchDependencyReport report, Func<Action?, int> show)
        {
            if (report.OpenDiagnosis is not { } open || !AgentEnabled) return show(null);
            bool requested = false;
            int choice = show(() => requested = true);
            if (!requested) return choice;
            if (choice == 2 && AgentEnabled) open();
            return 2;
        }

#if PCLLF_CLASSIC
        private static bool AgentEnabled => PCLLF.Classic.ClassicFrontend.AgentEnabled?.Invoke() == true;
#else
        private static bool AgentEnabled => GlassHomePage.AgentAvailable;
#endif
        internal static void OfferDiagnosis(StackPanel groups, IDialogCancelHost host, Action request)
        {
            string label = LauncherText.Get("取消启动并交给 LivingAgent 检查");
#if PCLLF_CLASSIC
            var button = new MyButton { Text = label, Height = 32, Padding = new Thickness(14, 0, 14, 0) };
#else
            var button = GlassControls.Command(label, size: GlassControls.Size.Compact);
#endif
            button.Name = "ReviewLaunchDependencies";
            button.HorizontalAlignment = HorizontalAlignment.Left;
            button.Margin = new Thickness(3, 0, 0, 10);
            button.ToolTip = LauncherText.Get("先停止本次启动，再选择仅在本地检查或确认发送摘要。");
            void Update() => button.Visibility = AgentEnabled ? Visibility.Visible : Visibility.Collapsed;
            void Changed() => button.Dispatcher.InvokeAsync(Update);
#if PCLLF_CLASSIC
            button.Loaded += (_, _) => { Update(); PCLLF.Classic.ClassicFrontend.AgentConfigChanged += Changed; };
            button.Unloaded += (_, _) => PCLLF.Classic.ClassicFrontend.AgentConfigChanged -= Changed;
#else
            button.Loaded += (_, _) => { Update(); LauncherAgentConfigStore.Changed += Changed; };
            button.Unloaded += (_, _) => LauncherAgentConfigStore.Changed -= Changed;
#endif
            void Review() {
                if (!button.IsEnabled || !AgentEnabled || host.CompleteDialog is not { } cancel) return;
                button.IsEnabled = false;
                request();
                cancel();
            }
            button.Click += (_, _) => Review();
            button.PreviewKeyDown += (_, e) => {
                if (e.Key != System.Windows.Input.Key.Enter) return;
                e.Handled = true;
                if (!e.IsRepeat) Review();
            };
            groups.Children.Insert(0, button);
        }

        // Never include file paths, log text, credentials or arbitrary strings read from a mod.
        internal static string DiagnosisSummary(Inspector.InspectionReport report)
        {
            var errors = report.Issues.Where(issue => issue.IsError).ToArray();
            var counts = errors.GroupBy(issue => issue.KindValue).Select(group => LauncherText.Format("{0} ({1})",
                LauncherText.Get(group.Key switch {
                    ModDependencyIssueKind.MissingRequired => "缺少必需前置",
                    ModDependencyIssueKind.DuplicateId => "重复模组",
                    ModDependencyIssueKind.VersionMismatch => "版本不匹配",
                    ModDependencyIssueKind.Incompatible => "模组冲突",
                    ModDependencyIssueKind.LoaderMismatch => "加载器不匹配",
                    ModDependencyIssueKind.LoadOrderCycle => "加载顺序循环",
                    _ => "依赖选择问题"
                }), group.Count()));
            return LauncherText.Format("启动前模组检查发现 {0} 个问题。已取消启动，游戏尚未运行。", errors.Length)
                + Environment.NewLine + string.Join(" · ", counts);
        }

        private static async void OpenAfterCancellation(ModMinecraft.McInstance instance, Inspector.InspectionReport report)
        {
            var window = ModMain.FrmMain;
            if (window == null) return;
            try {
                var launch = ModLaunch.McLaunchLoaderReal;
                // Confirm runs on the dispatcher while the launch worker is blocked on the dialog.
                // Yield until cancellation has unwound before allowing a preview or a relaunch.
                for (int i = 0; i < 100; i++) {
                    await Task.Delay(75);
                    if (!ReferenceEquals(window, ModMain.FrmMain) || !window.IsLoaded || !AgentEnabled ||
                        !ReferenceEquals(launch, ModLaunch.McLaunchLoaderReal)) return;
                    if (LauncherApplicationServices.IsLaunchActive() || ModMinecraft.McInstanceLock.IsLocked(instance)) continue;
                    string text = LauncherRepairService.BindReport(instance, DiagnosisSummary(report));
                    var session = LauncherRepairService.ForReport(text);
                    if (session == null) break;
#if PCLLF_CLASSIC
                    window.PageChange(FormMain.PageType.Launch);
                    window.AgentSession?.OpenCrashDiagnosis(text, session);
#else
                    window.OpenAgentCrashDiagnosis(text, session);
#endif
                    return;
                }
                ModMain.Hint(LauncherText.Get("启动已取消，实例尚未就绪。请稍后重新检查模组。"), ModMain.HintType.Red);
            } catch (Exception ex) {
                MeloongCore.Logger.Warn(ex, "LivingAgent launch review");
                ModMain.Hint(LauncherText.Get("启动已取消，无法打开诊断对话。"), ModMain.HintType.Red);
            }
        }
    }

    internal sealed class ModDependencyActivation
    {
        internal class Item : DependencyActivationItemData<Inspector.ModInfo>
        {
        }
        internal static string IssueKey(Inspector.InspectionIssue Issue)
        {
            return ModDependencyAutoFill.Service.IssueKey(Issue);
        }
        internal static ModDependencyAutoFill.Plan Prepare(string Root, Inspector.InspectionReport Report, CancellationToken Token)
        {
            return ModDependencyAutoFill.Service.Prepare(Root, Report, Token);
        }
    }
}
