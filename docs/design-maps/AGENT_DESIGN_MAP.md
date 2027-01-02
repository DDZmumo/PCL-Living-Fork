<!-- SPDX-License-Identifier: MPL-2.0 -->

# PCLLF 内置 Agent Harness 设计总图（Design Map）

> [Avalonia 三、四阶段导航](AVALONIA_MIGRATION_MAP.md) · WPF 接入层见 [Features/Agent](../../src/Shared/Desktop/Features/Agent)。Avalonia 对话和审批在 [Modern/Views/Living](../../src/Avalonia/Modern/Views/Living)，会话、检查工具与 MCP 授权在 [Backend/Living](../../src/Avalonia/Backend/Living)，共用 [Agent.Core](../../src/Core/PCLLF.Agent.Core)。

本文档定义 **PCL Living Fork (PCLLF)** 内置原生 C# Agent Harness 的完整架构、边界、工具链、安全门禁与分期落地路线。所有模块均遵循仓库现有 [架构边界](../../docs/ARCHITECTURE.md)、[公开发布约定](../../docs/PUBLISHING.md) 与 [来源与许可审计](../../docs/licensing-audit.md)。

---

## 1. 目标与核心约束

| 维度 | 目标与约束 |
| :--- | :--- |
| **原生形态** | 纯 C#（`.NET 10`）进程内 Harness，零 Node.js、零 WebView2、零额外外部常驻进程，不破坏精简单文件 `PCL-Living-Fork-<版本>.exe` 发布约定 |
| **成熟内核** | 基于微软官方 MIT 协议的 **Microsoft Agent Framework**：`Microsoft.Agents.AI.Harness` (`1.29.0`) + `Microsoft.Extensions.AI` (`11.1.0`) + `Microsoft.Agents.AI.OpenAI` / `Anthropic` + `ModelContextProtocol` (`2.4.1`) |
| **工作区定义** | 动态多根目录：**`Paths.Base`（PCL 所在目录） + 注册表 `LaunchFolders` 中登记的全部游戏目录（含 `LaunchFolderSelect` 与整合包模式目录）** |
| **中途插话** | 基于 `HarnessAgent` 内置 `MessageInjectingChatClient` 实现 Codex 式 **Mid-turn Steering**（运行中随时追加补充指令并实时转向，支持队列预览） |
| **全栈能力** | ① 实例 `mods/` / `config/` 巡检与修复；② 崩溃日志 + 近期环境变更四段分析；③ 启动器全部设置热修改与一键撤销；④ 账号凭据专用托管（明文永不入 LLM）；⑤ 系统操控工具链（文件/Shell/进程/可选 GUI）；⑥ 联网搜索与网页正文抓取 |
| **安全与许可** | 全部原创代码采用 `MPL-2.0`，全部新增 NuGet 采用 `MIT`，可纳入 `licenses/manifest.json` 并通过 `scripts/Check-Licenses.py` |

---

## 2. 总体分层架构

```mermaid
flowchart TD
    UI["src/WPF/Modern/Main (Glass UI + Markdig 1.6.0)<br/>对话流 / 队列插话 / Diff与设置撤销卡 / 审批弹窗"] --> HostBridge["Main Host Bridges<br/>Settings / Accounts / Instances / Crash / History"]
    UI --> AgentCore["PCLLF.Agent.Core (net10.0, 无 WPF 依赖)"]
    HostBridge --> AgentCore
    HostBridge --> Core["PCLLF.Core (PCLCS.dll)"]
    HostBridge --> WpfCore["PCLLF.WPF.Core (Windows 适配)<br/>JobObject / 剪贴板 / 可选 UIAutomation"]
    AgentCore --> Core
    AgentCore --> Harness["Microsoft.Agents.AI.Harness<br/>FunctionInvocation / MessageInjection<br/>Compaction / ToolApproval / Todo / Skills / MCP"]
    Harness --> Providers["LLM Providers<br/>OpenAI 兼容 (DeepSeek/Ollama/中转) / Anthropic"]
```

### 工程与命名空间落点

| 工程 | 目标框架 | 职责 |
| :--- | :--- | :--- |
| **`PCLLF.Agent.Core`**（新建） | `net10.0` | Harness 会话编排、Mid-turn Steering、多根工作区守卫、六大工具域、设置白名单目录、联网检索、审批与撤销模型、宿主桥接接口（无 WPF 依赖） |
| **`PCLLF.WPF.Core`**（扩展） | `net10.0-windows` | Windows 进程树托管（Job Object）、系统/硬件/网络信息、剪贴板、可选桌面截屏与 `UIAutomation` 操控适配器 |
| **`src/WPF/Modern/Main`**（接入） | `net10.0-windows` | 实现宿主桥接（对接 `Settings`、`AccountApplicationService`、`LauncherGameFolders`、`ModCrash`、`ModDependencyInspector`、`RecentEnvironmentChanges`、`EnvironmentHistory`）与 Glass 工作台对话页面 |
| **`tests/PCLLF.Agent.Tests`**（新建） | `net10.0` | 纯业务单元测试：工作区路径守卫与逃逸拦截、文件 Diff 编辑、Shell 截断与脱敏、设置白名单/双壳子/撤销、账号脱敏隔离、联网解析、Mid-turn Steering 端到端 Mock 验证 |

---

## 3. 多根工作区守卫（`AgentWorkspaceGuard`）

不采用单目录默认 `FileAccessProvider`，由 `PCLLF.Agent.Core` 维护动态多根工作区守卫：

1. **动态根集合解析**（每次调用实时读取，增删游戏目录即时生效）：
   - `Paths.Base`（PCL 启动器所在根目录）
   - 注册表 `LaunchFolders`（按 `|` 分割、取 `>` 后路径，对齐 `LegacyMinecraftFolders.cs`）
   - `LaunchFolderSelect`（`$` 展开为 `Paths.Base`）与 `LauncherGameFolders.Read()`（含整合包模式）
   - 统一经 `Path.GetFullPath` + 去除 `\\?\` 前缀规范化并按大小写不敏感去重
2. **安全边界与防逃逸**：
   - 解析符号链接 / Junction 真实目标（`ResolveLinkTarget(returnFinalTarget: true)`），再执行严格目录边界前缀匹配（防止 `D:\MC` 误匹配 `D:\MC_other` 或通过软链接逃逸）
   - **自保护**：即使位于 `Paths.Base` 内，禁止覆盖/删除当前运行的启动器主程序（`Environment.ProcessPath`）
   - **检索降噪**：`fs_glob` / `fs_grep` 默认跳过 `assets/`、`libraries/`、`saves/*/region/` 及 `.jar` 二进制体（显式传路径才读）
3. **默认工作目录**：
   - 默认 `cwd` 指向当前选中游戏目录 `ModMinecraft.McFolderSelected`；若选中具体版本隔离实例，向系统提示词同步注入 `activeInstancePath`、`activeGameRoot` 与完整 `workspaceRoots`。

---

## 4. 六大工具域与三档审批门禁

所有工具经 `ToolApprovalAgent` 与 `AgentApprovalPolicy` 分为三档：
- **L0（只读免批）**：安全只读、信息探测、联网查询
- **L1（受控写入）**：工作区内文件修改、常规设置调整、离线号管理；写前自动记录快照或触发 `EnvironmentHistory` 还原点，界面提供**一键撤销**
- **L2（高危强确认）**：Shell 执行、工作区外路径、高危设置（启动前命令/JVM/证书）、账号登出/重置/外置登录、杀进程、桌面 GUI 操控；每次强制弹窗展示精确命令或 `旧值 → 新值`

### 4.1 工作区文件与代码工具（`WorkspaceFileTools`）
| 工具 | 级别 | 能力 |
| :--- | :--- | :--- |
| `workspace_roots` | L0 | 列出 PCL 目录、全部登记游戏目录、当前活动目录与当前实例路径 |
| `fs_list` / `fs_glob` | L0 | 目录浏览与通配符搜索（内置大目录/二进制忽略策略与条目上限） |
| `fs_read` | L0 | 带行号分段读取，按最大行数/字节截断（防止多 MB 日志撑爆上下文） |
| `fs_grep` | L0 | 文本/正则检索，支持按实例/子目录限定范围与结果截断 |
| `fs_edit` | L1 | 精确片段替换（校验唯一匹配，返回 Unified Diff；命中实例目录时先打还原点） |
| `fs_write` / `fs_delete` | L1/L2 | 新建/覆写/删除文件（实例内写自动打还原点；工作区外默认拒绝或升 L2 审批） |

### 4.2 Minecraft 实例、Mod、Config 与报错分析工具（`LauncherInstanceTools`）
| 工具 | 级别 | 接入 PCLLF 现有模块 |
| :--- | :--- | :--- |
| `instance_list` / `instance_inspect` | L0 | `LauncherApplicationServices.Instances`、`MmcInstances`、实例目录布局（`mods/`、`config/`、`kubejs/`、`logs/`、`saves/`） |
| `mod_inspect` | L0 | `ModDependencyInspector` + `MmcComponentEditor`：直接返回 `.jar`（含 `.disabled`）的真实 Mod ID、版本、Loader、缺失前置、重复 ID、版本冲突、显式不兼容与加载环 |
| `crash_analyze` | L0 | `ModCrash`（`LegacyCrashAnalyzer` 脱敏报告 + 规则初判）+ `RecentEnvironmentChanges`（对比“上次正常启动”到“本次崩溃”期间的 Mod/Config 变更清单）+ `latest.log` / `hs_err_pid*` 尾部提取 |
| `restore_point_create` / `restore_point_list` | L0/L1 | `EnvironmentHistory`：AI 动手修 Mod/配置前自动创建还原点，支持列出历史还原点 |
| `mod_toggle` / `mod_autofill_plan` | L1 | 启停冲突 Mod、基于 `ModDependencyAutoFill` 生成缺失依赖补全方案 |
| `mc_resource_search` | L0 | 复用 `ResourceSearcher`（Modrinth / CurseForge 垂直检索） |

### 4.3 启动器设置热管理工具（`LauncherSettingsTools`）
基于 `LegacySettingsDefinitions.cs` 构建声明式白名单目录，不将 200+ 个 Key 裸注入提示词：
- `settings_search(query, scope?)`（L0）：按中文语义/分组检索可修改设置项，返回 Key、类型、合法枚举值/数值范围、作用域与当前值
- `settings_get(keys[], scope?, instanceId?)`（L0）：读取全局或指定实例设置
- `settings_patch(changes[], reason, scope?, instanceId?)`（L1/L2）：
  - 自动处理 `ShellScopedSettings`（Glass 工作台 / 经典壳子键自动映射）
  - 强类型与枚举范围校验；经 WPF `Dispatcher` 调用主链路 `Settings.Set` 实现热生效与设置页刷新
  - 写入前自动生成 `SettingsChangeBatch` 快照，支持聊天卡片**一键撤销**
  - **永久黑名单**（代码硬拦截）：所有 `encrypted == true` 凭据键、退役键（`IsRetiredSetting`）、内部协议/引导状态键
  - **L2 强制审批项**：`LaunchAdvanceRun` / `VersionAdvanceRun`、`LaunchAdvanceJvm` / `VersionAdvanceJvm`、`ToolDownloadCert`、`LaunchFolders`、`UiCustomNet`

### 4.4 账号凭据专用托管工具（`LauncherAccountTools`）
凭据只在 PCLLF 本地内存与加密注册表过手，**明文 Token 与密码永不进入 LLM 上下文和日志**：
- `account_list`（L0）：调用 `IAccountApplicationService.ReadSnapshot()`，只返回脱敏元数据（类型、昵称、UUID、过期状态、外置皮肤站列表）
- `account_switch`（L1）：在已有微软号、离线号、外置皮肤站账号间切换
- `account_offline_manage`（L1）：新增/切换/删除离线玩家名（经 `OfflineLoginPolicy` 校验）
- `account_ms_signin` / `account_ms_signout`（L2）：拉起本地 OAuth 授权流或退出账号，令牌直接加密落盘至 `HKCU\Software\PCL Living Fork\*_LF`
- `skin_site_manage`（L2）：增删选外置皮肤站（Yggdrasil / Authlib-Injector）；登录时唤起本地 Glass 密码输入框直连认证服，仅向模型回传 `{ ok, profileName }`
- `account_credential_reset`（L2）：弹窗二次确认后重置损坏的本地登录缓存

### 4.5 系统操控工具链（`SystemControlTools`）
- `shell_exec`（L2）：执行 PowerShell / `cmd.exe`；强制带 **HeadTailBuffer 首尾截断**、超时强杀、Windows **Job Object** 进程树回收、**环境变量脱敏**（过滤 API Key、Token 与启动器敏感变量）
- `process_list` / `process_kill`（L0/L2）：查看与结束卡死 `javaw.exe` 等进程
- `sys_info`（L0）：OS、CPU、GPU、内存、磁盘剩余空间、已发现 Java 列表、网络/代理探测
- `sys_open_path` / `clipboard_read` / `clipboard_write`（L1/L2）：在资源管理器定位目录或读写剪贴板
- **可选桌面 GUI 操控组（默认关闭，用户显式开启后注入）**：截屏 + Windows `UIAutomation` 控件树读取 + `SendInput`（实现放 `PCLLF.WPF.Core`）

### 4.6 联网搜索与网页读取工具（`WebSearchTools`）
1. **模型原生联网**：后端支持时启用 `HarnessAgent` 内置 `HostedWebSearchTool`
2. **`web_search`（L0）**：可插拔 `IWebSearchProvider`，支持 **Tavily / Bocha（博查）/ Brave / SearXNG**，外加免 Key 的 DuckDuckGo HTML 兜底（自动去噪返回标题、URL、摘要）
3. **`web_fetch`（L0）**：通过 `HttpClient` 拉取指定网页，纯 C# 去噪提取正文转为紧凑 Markdown 并按字节截断（专读 GitHub Issue、MC Wiki、Modrinth/CurseForge 页面；附带 SSRF 防护与正文防注入提示包裹）

---

## 5. Codex 式中途插话（Mid-turn Steering）机制

```mermaid
sequenceDiagram
    participant User as 用户 (Glass UI)
    participant Session as PclAgentSession
    participant Injector as MessageInjectingChatClient
    participant Loop as HarnessAgent (FunctionInvocation)
    participant Tool as PCLLF Tools

    User->>Session: 发送主任务 ("帮我排查这个整合包为什么进不去")
    Session->>Loop: RunStreamingAsync(messages, agentSession)
    Loop->>Tool: 调用 crash_analyze / mod_inspect
    User->>Session: 运行中途发补充 ("先别动 Create，重点看光影和 Sodium")
    Session->>Injector: EnqueueMessagesAsync(agentSession, [UserMessage])
    Tool-->>Loop: 返回工具结果
    Loop->>Injector: 下一轮推理前自动 Drain 队列
    Injector-->>Loop: 合并中途插话并继续流式输出
```

- 通过 `PclAgentSession.EnqueueSteeringMessageAsync(text)` 暴露给 UI：
  - 任务空闲时作为普通新轮次启动；
  - 任务运行中直接写入 `MessageInjectingChatClient.EnqueueMessagesAsync`，同时提供 `GetPendingSteeringMessagesAsync()` 供 UI 展示“待发送的插话队列”。

---

## 6. 分期落地里程碑

| 里程碑 | 范围 | 验收标准 |
| :--- | :--- | :--- |
| **M1（已完成）** | 搭建 `PCLLF.Agent.Core` + `tests/PCLLF.Agent.Tests` 并纳入 `PCL-Living-Fork.Modern.slnx`：完成 `PclAgentRuntime`（封装 `HarnessAgent` + Mid-turn Steering + OpenAI/Anthropic 工厂）、`AgentWorkspaceGuard`、文件/Diff 工具、Shell 执行器（首尾截断 + 环境变量脱敏 + 超时）、设置白名单目录与撤销批处理、账号脱敏桥接、实例/Mod/崩溃分析桥接工具、联网搜索与正文提取工具，以及全套单元测试 | `dotnet build` 与 `dotnet run --project tests/PCLLF.Agent.Tests` 7/7 全部通过（含基于 Fake `IChatClient` 的工具调用、审批拦截与 Mid-turn Steering 真实端到端测试）；现有产品工程与 `Check-Licenses.py` 零破坏 |
| **M2（已完成）** | 在 `src/WPF/Shared/ModernCore/Agent` 实现 Windows Job Object 守护、物理内存探测、Explorer 定位与 STA 剪贴板；在 `src/Shared/Desktop/Features/Agent/Application` 实现五套真实宿主桥接与 `LauncherAgentRuntimeHost` 装配入口，在 `LegacyCrashAnalyzer` 增加无弹窗分析汇总接口，并同步 `licenses/manifest.json`、`licenses/MPL-COVERED-FILES.txt`、`THIRD-PARTY-NOTICES.md` 与离线通知 | `PCL-Living-Fork.Modern.csproj` 构建通过，`PCLLF.Agent.Tests`、`PCLLF.Modern.Wpf.Tests` 与 `Check-Licenses.py` 全部通过，全部新增 NuGet 运行时依赖零遗漏 |
| **M3（已完成）** | 在 `更多 → AI 助手` 新增 `GlassAgentSettingsPage`（开关、协议/模型、设备加密 API Key、工具链与联网搜索、工作区预览）；在 `GlassHomePage` 顶部新增「主页 / AI」切换条（仅启用后显示，**主界面左侧栏保持不变**）；实现 `GlassAgentChatView`（左侧可折叠聊天记录栏 + 右侧 Markdig 流式聊天框、中途插话队列条、内联 L1/L2 审批确认条、设置一键撤销按钮）与本地持久化（`LauncherAgentConfigStore` / `LauncherAgentChatHistoryStore`） | `PCL-Living-Fork.Modern.csproj` 构建通过，`Check-Licenses.py`、`PCLLF.Agent.Tests` 与 `PCLLF.Native.Facade.Tests --group glass-shell` 验收通过 |
| **M4（已完成核心项）** | 系统提示词升级（静态 KV 缓存前缀 + 予生/Living 人设与排错行为约束）、崩溃弹窗一键「AI 深度诊断」、`AgentSkillsProvider` 内置 3 套 MC 排错技能 + 只读自定义 `SKILL.md` 目录、极简可选 `mcp.json` 高级配置与 L2 审批门控；后续扩展项：可选桌面 GUI 操控（UIAutomation / SendInput）与 DSH/ACP 外部引擎适配层 | `PCLLF.Agent.Tests`（含 `prompt-skills-and-mcp`）、`PCLLF.Modern.Wpf.Tests`、`PCLLF.Native.Facade.Tests` 及 Release 实机验收通过 |
