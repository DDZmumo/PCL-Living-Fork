// SPDX-License-Identifier: MPL-2.0
namespace PCL;

internal static class LauncherExperiments {
    public const string Icon = "F0 M7,2 H17 V4 H15 V9 L21.4,18 Q23,22 19,22 H5 Q1,22 2.6,18 L9,9 V4 H7 Z M11,4 V9.6 L8,14 H16 L13,9.6 V4 Z M6.6,16 L4.2,19.4 Q4,20 5,20 H19 Q20,20 19.8,19.4 L17.4,16 Z";
    public static string RenderingHelp => LauncherText.Get("优先 GPU 会对支持的界面效果使用 HLSL。此处的选择不影响地图与投影预览。");
    public static string PrepareHelp => LauncherText.Get("并行准备互不依赖的启动任务，保留文件、登录和模组检查。");
    public static string TimingHelp => LauncherText.Get("在启动日志中记录各阶段耗时，包括准备游戏进程和等待游戏窗口。");
}
