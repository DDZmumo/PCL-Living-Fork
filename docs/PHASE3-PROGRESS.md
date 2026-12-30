# 第三阶段 Windows Avalonia 迁移记录

[第三阶段路线图](../PHASE3-WINDOWS-AVALONIA.md) · [跨平台记录](../linux/docs/PHASE4-PROGRESS.md) · [PR #265](https://github.com/DDZmumo/PCL-Living-Fork/pull/265)

以 `avalonia-migration` 的 `39e70ddb` 为 WPF 基线。稳定入口、经典版与现代 WPF 仍保留。开发预览使用 `linux/Desktop.Windows` 的独立 ModernOnly 宿主、一个 `LauncherSession` 和单独的预览目录。停用预览后可以直接返回 WPF。表中“受限”表示已覆盖部分路径，未验收的功能不作为替换依据。

## 页面及服务映射

| 阶段及原文件或功能 | Avalonia 控件或共享服务 | 现代 | 经典 Avalonia | 自动验证 | 画面证据与待办 |
| --- | --- | --- | --- | --- | --- |
| A1 · 入口、会话、Java、启动 | Desktop.Windows、DesktopRuntime、GameLaunchService、InstalledGameService、GameProcessRunner | 受限 | 未接入 | Tests.Desktop、SessionTests、SharedRuntimeTests | Windows 测试 JVM，Kali 试玩见 demo-menu.png。Windows 完整游戏和 WPF 性能对照待测 |
| A2 · GlassControls、GlassPresentation、ModAnimation | Avalonia.Shared/Motion、WorkbenchStyles、WorkspaceHost.Controls | 部分 | 未接入 | 待补公共控件样例 | 快速反向、键盘、虚拟列表及回收待测 |
| A3 · GlassLauncherView、GlassShellIntegration、动态路由 | MainWindow、ShellNavigation、WorkspaceHost | 受限 | 未接入 | workbench_x11.py | 标题、左轨、主页已有，跨屏拖动、主页扩展待验收 |
| A3 · 账号、Java、实例、启动诊断 | WorkspaceHost.Accounts、Settings、Instances、Library | 受限 | 未接入 | BackendTests、SessionTests | 登录取消、真实授权、实例副本层级待核对 |
| A3 · 资源、安装、任务、克隆与导出 | WorkspaceHost.Downloads、Projects、Library、DesktopJob | 受限 | 未接入 | SessionTests、BackendTests | 当前只提供整个目录的私人备份。MMC、依赖事务、分享向导和多任务界面待接入 |
| A3 · C# 生成的 GlassHelpPage、GlassLogsPage、GlassLinksPage、GlassAboutPage | WorkspaceHost.Help、HelpDetail、Logs、Links、About，复用 LogExportBackend 和内置数据 | 受限 | 未接入 | InformationTests、workbench_x11.py、demo_x11.py | cd3a6a58 的 help-detail、demo-logs、links-filtered、about-notices。部分示例操作未接入 |
| A3 · 个人设置、联机和 Agent | WorkspaceHost.Settings、Room、Living，复用 Agent.Core | 受限 | 未接入 | workbench_x11.py 的外观与 Living 组 | 按第四阶段矩阵保留已有记录，未做 Windows 完整业务对照 |
| A4 至 A7 · 经典界面、媒体、双端切换、淘汰 WPF | 待独立验收 | 未完成 | 未接入 | 保留原 WPF 回归 | 尚无替换或删除原入口的依据 |

## 合入前的保护项

`91e91f73` 复用 PCL 隔离规则，阻止未知目标写入，阻止加载失败或过期的配置覆盖原件。安装完成只在原流程和原选择均有效时切换。取消请求发生在提交过程中时，由生产者的实际返回结果决定是否执行收尾。Kali 测试 131 项通过。Windows 的 VSTest 读取父进程被拒，临时控制台直接调用其中 13 个保护用例通过。

## A1 验收命令与边界

```powershell
python scripts/Test-LocalCi.py --suite avalonia-desktop --config Release
python scripts/Test-LocalCi.py --suite avalonia --config Release
dotnet run --project linux/Desktop.Windows -c Release
```

第一条需要交互式 Windows 桌面及指向 JDK 21 的 JAVA_HOME。测试用空配置、真实 Win32 窗口和临时编译的 Main.java，实例元数据模拟 1.21.1。它检查试玩授权参数、中文与韩文混合路径、带空格和表情的参数、正常退出、就绪前退出、崩溃及取消，测试结束后清理自己的临时目录。第二条使用 VSTest。第三条打开常规预览，使用预览配置。

2026-12-31，Windows x64，200% 缩放，Release。一次独立进程从构造应用到窗口可见且实例选中为 4165 ms。完成四次进程验证后，静置 3 秒再测 2 秒，CPU 为单核的 19.40%，私有内存 337.2 MiB。连续请求 60 个合成批次，提交至渲染完成的 p50 为 13.3 ms，p95 为 15.8 ms。这是预览测试宿主的采样，无法由此推断屏幕呈现帧率或与 WPF 的性能差异。

JDK 21 在目录名含表情时曾报告 URL 解码错误。目录改为中韩文与空格、表情保留在参数中后通过。未做真实 IME 组合输入、不同 DPI 显示器间拖动、100% 至 150% 系统缩放、冷暖启动分组及同机 WPF 性能对照。Windows 未使用用户游戏与账号。截图和日志仅保存在本地测试输出目录。
