# Avalonia 迁移与开发规范

适用于现代 WPF 功能迁移，以及 Windows、Linux、macOS 上的 Avalonia 开发。团队统一约定**依赖方向、用户数据安全和可验收的行为**。页面拆分粒度、C# 与 AXAML 的选择、开发工具和日常工作流程由贡献者按任务决定。

[运行与打包](src/Avalonia/README.md) · [工作台页面清单](src/Avalonia/docs/WORKSPACE-PAGES.md) · [架构与旧路径对照](docs/ARCHITECTURE.md)

## 一、代码放在哪里

| 改动 | 优先落点 | 需要守住的边界 |
| --- | --- | --- |
| 启动、安装、实例、账号等通用业务 | [Core](src/Core) 和 [Components](src/Components) 的中立项目 | 复用已有服务，不在新界面复制业务引擎或实例锁 |
| 桌面工作区、任务队列、设置与业务编排 | [Backend](src/Avalonia/Backend) | 保持无窗口可测，不依赖 Avalonia 控件或具体宿主 |
| 系统能力契约、路径和平台规则 | [Platform](src/Avalonia/Platform) | 不向公共契约暴露窗口句柄、COM 或 AppKit 对象 |
| 工作台页面、导航、状态与通用控件 | [Modern](src/Avalonia/Modern) 和 [Shared](src/Avalonia/Shared) | 三端共用页面，通用控件不依赖具体页面 |
| 原生窗口、文件管理器、系统 Java、媒体 | [Windows](src/Avalonia/Windows)、[Linux](src/Avalonia/Linux)、[macOS](src/Avalonia/MacOS) | 宿主负责装配，各端互不引用，公共项目不反向引用宿主 |

新增系统能力时，先查[已有契约](src/Avalonia/Platform/Contracts)，由宿主通过 `DesktopServices` 或 `DesktopHostServices` 提供实现。界面根据当前环境的实际能力决定是否开放操作，受限时说明原因。例如，新增 Linux JDK 搜索目录可以从 [LinuxJavaDiscovery](src/Avalonia/Linux/Java/LinuxJavaDiscovery.cs) 入手，候选校验仍复用 [JavaDiscovery](src/Avalonia/Backend/Java/JavaDiscovery.cs)。

默认 ModernOnly 预览包保持独立，不引入 WPF 前端或其他平台的宿主。注意区分 `src/Avalonia/Shared` 与含有 WPF 专用代码的 `src/Shared`。确需跨项目共享源码时，明确列出文件和编译方，检查条件编译及重复收录。

## 二、怎样算迁移完成

以[现代 WPF 工作台](src/WPF/Modern/Main/Glass) 的实际行为为基线。建议每次选一条能走通的用户路径，既看 XAML，也查 C# 构建的控件、命令、快捷键和后台调用。

- **入口和结果一致。** 用户能找到入口、完成操作、看到结果。涉及保存的功能要验证重开后的状态。平台限制或有意调整的交互在 PR 中说明。
- **异常路径可恢复。** 按场景覆盖空数据、失败、取消、重试和返回。尚未接通的功能不要显示成功，也不要静默移除原有能力。
- **改动不影响无关功能。** 迁移页面时保留现有数据格式、程序集身份和启动参数。确需改变兼容行为时，单独说明影响与回退办法。

例如迁移[帮助页](src/Avalonia/Modern/Views/About/HelpPage.cs)，可以用「搜索 → 滚动 → 打开详情 → 返回」验收。返回后应保留查询词和列表位置。再检查受限操作，确认帮助内容不能直接启动外部程序。

## 三、页面和异步任务

代码风格沿用 [.editorconfig](.editorconfig) 和相邻模块。能复用现有控件或服务时优先复用，不必为了迁移一个页面统一改写其他页面。

- **页面归属。** 功能放在 `Modern/Views/<功能>/`，跨页状态放在对应的 `Workbench.*`。优先扩展已有页面组，新页面组由 [WorkspacePages](src/Avalonia/Modern/Shell/WorkspacePages.cs) 创建、[WorkspaceLayout](src/Avalonia/Modern/Shell/WorkspaceLayout.cs) 分派。保持 `WorkspaceHost` 只负责挂载和释放。
- **导航与交互。** 新路由要核对[分组和返回历史](src/Avalonia/Modern/Shell/ShellNavigation.cs)。现有部分路由按枚举范围匹配，插入新值时检查相邻页面。沿用主题、翻译和控件样式，保留键盘操作、焦点和自动化标识。
- **异步回写。** 请求开始前捕获 [PageContext](src/Avalonia/Modern/Shell/PageContext.cs) 的当前令牌。回到 UI 线程后先检查取消状态，涉及实例或重复查询时再核对目标身份和请求顺序。同一路由也可能重绘，只比较页名不足以拦住旧结果。
- **任务归属。** 离页时取消页面查询、解除订阅并释放页面持有的资源。下载、安装和游戏进程由运行时管理，切页只停止观察。用户明确取消任务后，等待写入、回滚和清理完成再释放实例占用。

改动异步页面时，试一次「实例 A 发起慢请求 → 切到 B → 返回 A 并刷新」。旧结果不能覆盖新内容，重复进入也不应让一次点击触发多次操作。

## 四、数据与资源安全

试运行前将 `PCLLF_PREVIEW_HOME` 设为临时目录的绝对路径。**手动选中或导入的外部游戏目录仍会被实际读写。** 安装、删除、更新和恢复测试使用临时夹具或副本。

- 写入前核对目标实例和目录。移入废纸篓失败或用户取消时保留原文件，禁止改为永久删除。
- 导入旧配置时只读来源，按白名单解析。导入的 Java 路径只作候选提示。日志、截图、夹具和提交中不要包含真实凭据。
- 移动资源要同步检查大小写、`Link`、`LogicalName` 和 `avares://` 引用。保留源码许可头，新增第三方资源时核对来源与包内许可声明。

## 五、按改动范围验证

先做能证明本次改动有效的最小验证。影响跨项目契约、公共组件或发布流程时再扩大范围。无需为每个局部调整重复跑完整套件。

| 改动范围 | 建议从这里开始 |
| --- | --- |
| 单个页面或样式 | 构建 Modern，在受影响宿主走一遍实际操作，按需检查深浅色、缩放和键盘 |
| 导航、返回、页面取消 | `ShellTests`，再检查快速切页、切实例和关闭窗口 |
| Java、文件、下载等业务 | 在 [Backend 测试](tests/Avalonia/Backend) 选择对应测试类，如 `JavaDiscoveryTests`、`ResourceLockIsolationTests`、`DesktopJobQueueTests` |
| 平台实现 | 用替身验证公共逻辑，在对应系统核对原生行为和能力缺失时的提示 |
| 项目关系、主题或资源 | `python3 scripts/Check-AvaloniaLayout.py`，再构建受影响项目 |
| 共用打包逻辑 | `python3 src/Avalonia/package.py` 同次比较三端共享程序集，涉及 Windows 自包含包时另验该模式 |

例如，改动返回历史时可在仓库根目录运行下面的命令。确认过滤器匹配到了预期用例。

```sh
dotnet test tests/Avalonia/Backend -c Release --filter 'FullyQualifiedName~ShellTests'
```

Windows 桌面夹具是可执行程序，需要交互桌面和 JDK 21，使用 `python scripts/Test-LocalCi.py --suite avalonia-desktop --config Release`。交叉编译、打包检查与原生运行分别记录。

## 六、协作与提交

建议按可独立验证、可回退的功能分批提交。文件移动与引用修复放在同一批。PR 写清用户能感受到的变化、验证方式、已测平台和已知差异。涉及数据变更时补充恢复方法，界面变化可附脱敏截图。

**使用 AI 辅助开发时，建议自己在仓库根目录创建一份本地说明。** Codex 使用 `AGENTS.md`，Claude Code 使用 `CLAUDE.md`，其他工具按其约定命名。选一份即可，可以像下面这样写明任务、环境和协作偏好。

> 我在 Linux 上迁移帮助页，重点检查返回后的搜索词和滚动位置。先验证帮助页，改到公共导航时再跑 ShellTests。没有实测的系统请标为未测。

根目录的 `AGENTS.md` 已被 Git 忽略。其他个人说明可按需加入本地的 `.git/info/exclude`。适合全体贡献者的约定再补充到这份规范。
