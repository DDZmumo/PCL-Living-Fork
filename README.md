> [!WARNING]
>
> <table>
> <tr>
> <td valign="middle"><img src="docs/assets/finals-week.gif" alt="双手托脸、眼含泪光的小表情" width="96" height="96"></td>
> <td valign="middle">
> <strong>📚 主维护者的期末周通知</strong><br>
> 我已经进入期末考试周啦！1.8.2 发布后，PCL-LF 的开发可能会暂缓约一个月。谢谢大家的理解，考完试见！<br>
> 可惜了，没能在本月之内赶出 PCL-LF 2.0，我还是去新宿打一架吧。<br>
> —— 2026年12月23日
> </td>
> </tr>
> </table>

<div align="center">

<a href="https://github.com/DDZmumo/PCL-Living-Fork/releases/latest"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/assets/pcllf-preview-dark.svg"><img src="modern/Main/Images/Branding/PCLLF.svg" alt="PCL Living Fork 正式版图标" width="90" height="90"></picture></a>

# PCL Living Fork

源自 [Plain Craft Launcher (PCL)](https://github.com/Meloong-Git/PCL)、基于 **C# / .NET 10** 独立演进的现代化 Minecraft 启动器

*双形态高颜值界面 × 装包防翻车护盾 × 开箱即用的顺手体验 —— 让每一次点下「启动游戏」都像追新番一样愉快* (｡•̀ᴗ-)✧

[![Latest Release](https://img.shields.io/github/v/release/DDZmumo/PCL-Living-Fork?style=flat-square&label=Release&color=3b82f6)](https://github.com/DDZmumo/PCL-Living-Fork/releases/latest)
[![Build](https://img.shields.io/github/actions/workflow/status/DDZmumo/PCL-Living-Fork/build.yml?branch=main&style=flat-square&label=Build)](https://github.com/DDZmumo/PCL-Living-Fork/actions/workflows/build.yml)
[![Platform](https://img.shields.io/badge/Platform-Windows%20x64%20%7C%20.NET%2010-64748b?style=flat-square)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![Downloads](https://img.shields.io/github/downloads/DDZmumo/PCL-Living-Fork/total?style=flat-square&label=Downloads&color=3b82f6)](https://github.com/DDZmumo/PCL-Living-Fork/releases)
[![QQ 交流群](https://img.shields.io/badge/QQ%20%E4%BA%A4%E6%B5%81%E7%BE%A4-%E7%82%B9%E5%87%BB%E5%8A%A0%E5%85%A5-12B7F5?style=flat-square&logo=tencentqq&logoColor=white)](https://qm.qq.com/q/MX1RivlHeE)

[PCL-LF 官网](https://pcllf.ddzmumo.top/) ·
[PCLLF-Web 仓库](https://github.com/DDZmumo/PCLLF-Web)<br>
[下载最新正式版](https://github.com/DDZmumo/PCL-Living-Fork/releases/latest) ·
[上一正式版 1.8.3](https://github.com/DDZmumo/PCL-Living-Fork/releases/tag/v1.8.3) ·
[CNB 国内镜像](https://cnb.cool/ddzmumo/PCL-Living-Fork/-/releases) ·
[历史版本](https://github.com/DDZmumo/PCL-Living-Fork/releases) ·
[问题反馈](https://github.com/DDZmumo/PCL-Living-Fork/issues/new/choose) ·
[加入 QQ 群](https://qm.qq.com/q/MX1RivlHeE)<br>
[Code signing policy · 代码签名政策](https://pcllf.ddzmumo.top/code-signing/) ·
[Privacy policy · 隐私政策](https://pcllf.ddzmumo.top/privacy/)

</div>

> **✨ 1.8.4 正式版**<br>
> 现在可以**为每个实例固定登录方式**，用**模组星图**查看依赖，按分组整理收藏。启动失败时，LivingAgent 可引导修复缺失的模组依赖，并支持撤销本次修复。<br>
> Windows x64 需要 [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0) · [查看 1.8.4 完整更新说明 →](https://github.com/DDZmumo/PCL-Living-Fork/releases/tag/v1.8.4)

<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/preview-workbench-dark.webp">
  <source media="(prefers-color-scheme: light)" srcset="docs/assets/preview-workbench-light.webp">
  <img src="docs/assets/preview-workbench-dark.webp" alt="PCL Living Fork 现代工作台主界面预览" width="100%">
</picture>

<sub>现代工作台主界面（随 GitHub 深浅色主题自动切换昼夜外观）</sub>

<details>
<summary>点击展开更多界面预览 · 昼夜主界面与个性化设置</summary>
<br />
<table>
  <tr>
    <td align="center" width="50%"><img src="docs/assets/preview-workbench-dark.webp" alt="现代工作台主界面（深色）" width="100%"><br /><sub>现代工作台 · 深色夜间外观</sub></td>
    <td align="center" width="50%"><img src="docs/assets/preview-workbench-light.webp" alt="现代工作台主界面（浅色）" width="100%"><br /><sub>现代工作台 · 浅色白天外观</sub></td>
  </tr>
  <tr>
    <td align="center" width="50%"><img src="docs/assets/preview-personalization-dark.webp" alt="个性化与双界面切换（深色）" width="100%"><br /><sub>个性化与双界面热切换 · 深色</sub></td>
    <td align="center" width="50%"><img src="docs/assets/preview-personalization-light.webp" alt="个性化与双界面切换（浅色）" width="100%"><br /><sub>个性化与双界面热切换 · 浅色</sub></td>
  </tr>
</table>
</details>

</div>

---

## 这里是 PCLLF

**PCL Living Fork（PCLLF，原 LivingPCL）** 是由 [DDZmumo](https://github.com/DDZmumo) 独立维护的 Minecraft 启动器分支。它诞生于 [PCL](https://github.com/Meloong-Git/PCL) 的血脉，在全量跃迁至 **C# / .NET 10 + WPF** 的过程中曾以 [PCL-CE](https://github.com/PCL-Community/PCL-CE) 为同源工程参考，如今已成长为一条独立演进的分支：

**老玩家习惯的目录兼容、丝滑动效都在；而现代磨砂工作台、防冲突装包、三方差异更新、环境还原点、存档备份、2D/3D 存档与种子探索、内置联机，以及可选的 LivingAgent 智能助手，也一次给你配齐** ( •̀ ω •́ )✧

> **入坑前的小提醒与反馈规范**
> - **独立分支，各自维护**：PCLLF 与 **官方 PCL**、**PCL-CE** 互不隶属，架构与版本号均不同。遇 Bug 或许愿新功能请使用 [本仓库 Issue 模板](https://github.com/DDZmumo/PCL-Living-Fork/issues/new/choose) 提交，日常提问欢迎先来 [QQ 交流群](https://qm.qq.com/q/MX1RivlHeE)，**千万别跑到官方 PCL 或 PCL-CE 仓库串门反馈哦** (´-ω-｀)
> - **反馈前的小核对**：请先更新到最新版并[搜索已有 Issue](https://github.com/DDZmumo/PCL-Living-Fork/issues?q=is%3Aissue)；报 Bug / 卡顿 / 崩溃时请按模板附上当次 `PCL/LF_log*.txt`、错误报告 ZIP 或日志窗口的 **「导出运行栈」ZIP**（上传前记得打码隐私），并如实注明是否借助 AI 整理；**Minecraft 自己崩溃请先用 HMCL 或官方启动器交叉排除**后再来报修。
> - **开箱即用**：Minecraft API 与 CurseForge 第三方 API 均已获批，正式发行版内置自有 Client ID 与正式 API Key（实际可用性以对应平台政策为准）。

## 核心亮点

### 界面与颜值 · 两种画风随时切
- **现代工作台 × 经典界面双壳热切换**：想要独立窄导航栏、磨砂分层与弹簧动效的**现代工作台**，还是怀念原汁原味的**经典 PCL 界面**？「设置 → 个性化」一键切换，当前实例、背景音乐、收藏与备注统统无缝衔接。
- **会呼吸的桌面个性化**：默认深色主题，右上角随时昼夜切换（经典界面内置角色背景也会随昼夜换装 ♪）。支持 Win11 原生桌面合成磨砂 / Win10 DWM 模糊回退、**图片与视频壁纸**、导航栏自定义调色、**背景音乐音频可视化波形与单曲循环**（柱状 / 线式 + 独立配色），两套界面共用**极致视觉、均衡模式（默认）、性能模式**三档视觉效果。均衡模式保留磨砂与切页动效，性能模式暂停动态壁纸和频谱，背景音乐仍可播放。
- 在「设置 → 语言」选择简体中文或 English，预览会立即变化。保存后可立即重启启动器，也可稍后再重启。Minecraft 的语言设置保持不变。
- 在「实例设置 → 登录方式」选择**保持默认、正版登录、离线登录或外置登录**。固定登录方式时，点「确定」后选择账号或角色，外置登录先选择服务器。选好后自动返回，取消则保留原设置。启动页的锁表示该实例已固定登录方式。点击账号卡或左下角头像可以切换同一方式下的账号或角色。账号和凭据仍由本机账号库管理。
- **懂你心意的账号与外观**：现代工作台拥有独立账号卡片，支持按账号/角色自定卡片背景、**直接拖入 Yggdrasil 外置登录卡片**预填服务器；双界面共享皮肤库与披风管理，普通实例和 MMC / Prism 实例的离线角色使用内置 `authlib-injector` 加载本地皮肤与披风。使用外置登录时，首次准备认证组件和连接认证服务器可能需要联网。

### 资源与 Mod · 装包不再踩雷
- **全局收藏 & 多选批量装包**：跨页面同步在线项目收藏；勾选多选即可把 Mod、资源包、光影包、地图、数据包一键批量装进目标实例，自动匹配版本与加载器，多个 Mod 共用的前置只下一次，省心到飞起。
- **模组星图**可从模组下载详情页顶部或本地依赖关系图打开。选择具体文件查看前置，点击节点可切换中心，滚轮缩放，拖动平移。扩展和关联来自已缓存或平台查询到的文件声明，数据可能不完整。请单独核对本地安装状态和兼容性。
- **下载前防冲突 & 自动补前置**：下载和批量安装前自动对照实例已启用的 Mod，撞车就提前标出并跳过冲突项；在「设置 → 下载与资源」还能开启自动下载必需前置，告别反复“进游戏→报错→补前置”的痛苦循环。
- **火眼金睛的依赖关系图与启动前修复**：深度解析 Fabric（含覆盖/别名/内嵌依赖）、Forge / NeoForge（版本范围与 Jar-in-Jar）及多加载器通用 JAR，圆角关系图一眼看清前置与冲突；启动前可一键补齐缺漏或启用被禁用的前置、从原始归档恢复整合包误删文件，并对加载器/版本不匹配或冲突模组提供安全禁用修复。
- **大型投影 3D 预览 & 贴心资源管理**：直接在启动器里旋转、分层、统计方块，预览 Litematica、Sponge 与原版结构文件，与世界预览共用 **D3D11 硬件加速（自动回退 CPU）**体素引擎并读取客户端、模组与 KubeJS 材质；支持资源简介 MCIM 一键译文、同 Mod 跨版本精准替换与重复项筛查，CurseForge 地图自动归档解压不覆写同名存档。

### 存档预览与种子探索 · 2D 俯瞰与 3D 无缝漫游
- **只读存档预览 × 混合视口**：现代工作台与经典界面均可直接打开实例存档进行**只读预览**，拉远以 2D 瓦片俯瞰全局、拉近自动切入 3D，也可单独选择自由飞行；通过共享体素渲染表面在支持时启用 D3D11 硬件加速、无硬件时自动回退 CPU，全程不改动原存档文件。
- **种子探索器 & 群系结构定位**：「更多 → 种子探索器」支持手动输入或从存档工具栏直接带入种子，内置 `cubiomes` 群系与结构预测，支持坐标定位、群系/结构搜索与自定义图钉标记；存档中未生成的区域可按种子叠加补全，已生成或挖空位置保持原状。
- **原版与模组真实区块生成**：支持在独立临时目录内调用本机客户端实时生成精确区块（缺少客户端或 Java 时自动回退估算地形），关闭预览即回收子进程；支持加载数据包，运行第三方模组世界生成前会单独提示确认。

### LivingAgent · 可选内置启动器 AI 助手
- **默认关闭、双界面无缝集成**：完全可选，默认不开启；在「更多 → LivingAgent」启用后，主页顶部新增「主页 / Living」纵深切换（不替换主界面侧栏），游戏崩溃诊断页也可一键交由助手排查，并可自由开关「予生」助手形象。
- **多服务商官方预设 + 本地部署**：内置 12 家官方预设（DeepSeek、OpenAI、Claude、Gemini、Qwen、GLM、Kimi、MiniMax、豆包、Grok、硅基流动、OpenRouter，配官方标准 SVG 图标并锁定官方协议与地址），同时支持**本地部署**（Ollama / LM Studio 等，无需密钥）与**自定义兼容接口**；支持自动拉取模型列表、多档推理强度、可视化上下文窗口与 95% 自动压缩、图片与大日志附件、自动对话命名、排队消息与中途插话。
- **启动器专属工具链、Skills 与 MCP 扩展**：可在启动器目录与已登记游戏目录内排查崩溃日志、检查 Mod 与配置、检索并修改启动器设置、查看实例与账号元数据、联动存档与种子预览；支持按需启用系统命令、网页搜索与读取、自定义 `SKILL.md` 技能目录以及外部 `mcp.json`（stdio / HTTP）服务器。
- **启动失败后的依赖修复**可从启动前依赖检查或崩溃报告进入。选择「仅本地检查」可跳过模型发送，查询在线前置时会另行询问。核对实例和方案后再确认，启动器会先创建还原点，修复后复查依赖。重新启动游戏和确认进入游戏分别由你操作。当前会话可撤销本次修复，后续已改动的文件会受到保护。
- **发送前请留意隐私**：提问、随消息发送的附件内容和诊断报告会发给所选模型服务。点击崩溃分析不会自动发送，而是先在输入框中展示可编辑的诊断报告预览与目标服务地址，由你删改敏感信息并明确确认后才会发送（或加入发送队列）。使用云端模型时，这些内容会离开本机。如需本地处理，请选择本机运行的模型，关闭联网工具、云端搜索和外部扩展。
- **本地存储与工具审批**：聊天记录以及模型和搜索服务的 API Key 均使用 Windows DPAPI（`CurrentUser`）加密保护，绑定当前 Windows 用户；旧版设备密钥密文会在读取时自动迁移，若在无法解密的用户环境下加载，会保留其余配置并提示重新填写密钥。仍请勿分享 `agent-config.json`。默认使用「请求批准」，可调整审批模式；选择「完全访问」后，已启用的常规工具可免确认执行，但文件并发冲突复核、还原点失败等高风险提示仍会强制确认，新对话也会沿用审批模式。系统命令可能访问工作区外的数据，请仅在信任模型与任务时开启。

### 整合包、日志与兜底 · 随便折腾不怕炸
- **独立游戏日志窗口**：开启「显示启动日志」后在同屏右下角展开，默认不抢焦点。日志按时间、线程和级别分色，支持按类型筛选，实时盯紧游戏进程的 **CPU / GPU / 内存占用**，支持复制全部日志或一键**导出「运行栈」ZIP**，启动前的模组检查和修复过程也会记录在内。
- **MultiMC / Prism 实例 & 启动提速**：直接导入兼容实例并在专用侧栏管理组件、Java、历史与导出（边界见 [MMC 兼容范围](docs/mmc-compatibility-scope.md)）；复用已验证的运行文件。普通实例使用「调优 G1GC」时，会根据 Java 版本与内存分配调整分区大小，启动更利落。
- **克隆和导出**：先克隆独立副本测试，再预览差异并迁移回原实例。导出时可选择整合包图标、筛选资源，按需附带启动器。存档、截图和服务器列表默认不勾选。
- **整合包模式**：作者可以设置哪些功能隐藏、只读或在修改前提醒。玩家可以从启动器版本卡片查看限制，选择临时解除或记住选择。首次安装时，启动画面会显示整合包的准备步骤。
- **整合包更新**：从本地、CurseForge 或 Modrinth 更新，按新增、更新、移除和保留个人修改分类查看变更。
- **环境还原点 + 存档自动备份**：改坏环境一键整套回滚且**绝不回退存档进度**；正常退出与更新前自动备份世界，在「设置 → 备份与还原」可按全局或实例配置保留策略与专用备份目录。
- **内置陶瓦联机 & Java 一键管理**：开黑直接用内置陶瓦联机（Terracotta），带分步引导、成员列表与组件 SHA-256 校验更新（异常自动回退适配版）；「设置 → Java」按主版本分组呈现本机 Java，可按发行版、主版本、架构和包类型检查更新。下载时可选启动器管理的 ZIP，支持的发行版还可把官方 MSI 保存到桌面。选择静默安装会请求管理员授权，安装后重新搜索本机 Java。

### 日常小心思 · 越用越顺手
- **一键续玩 & 跨版本键位同步**：主页「继续游玩」卡片自带存档封面，通过 Quick Play 直接飞进上次的世界；基础按键、鼠标、视场角与音量按类跨版本同步，带按键搜索与冲突检测，换新整合包再也不用重绑一套键位 ( ´ ▽ ｀ )ﾉ
- **自定义主页 & 工具百宝箱**：支持空白、社区预设、本地 `Custom.xaml` 与联网主页；顺手备好今日人品、内存优化、游戏垃圾清理与自定义文件下载。
- 想要解锁官方原版专属主题色等特权？欢迎去[爱发电赞助原作者龙腾猫跃](https://meloong.com/afd/a/LTCat)获取官方快照版 ♪(^∇^*)

## 运行环境与获取方式

| 项目 | 说明 |
| --- | --- |
| **运行要求** | `1.4.0` 及后续版本基于 **C# / .NET 10 (Windows x64)**。运行或自动升级前请先安装 [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)。 |
| **发布附件** | GitHub Release 提供精简框架依赖版：单独 `EXE` 内含旧版更新兼容桥，`ZIP` 内为精简启动器主程序，二者哈希不同，均可在 `SHA256SUMS.txt` 中核验。 |
| **下载与更新源** | 国内推荐走 [CNB Releases](https://cnb.cool/ddzmumo/PCL-Living-Fork/-/releases)（启动器默认更新源，可随时切回 GitHub）；默认仅推正式版，也可在「设置 → 更新」开启预发布通道。 |
| **数据与历史兼容** | 完整继承原有 `PCL`、`.minecraft` 目录与 `PCL\Setup.ini`（兼容旧 `LivingPCL2-Re` 更新入口）；微软登录使用独立 `_LF` 注册表键隔离令牌，不与其他分支打架。旧 `.NET Framework 4.8` 版本（`1.3.4`、`1.3.5-pre-3`）可在 [历史 Releases](https://github.com/DDZmumo/PCL-Living-Fork/releases) 找回。 |

## 更新日历与 Commit 日历

<div align="center">

<a href="https://github.com/DDZmumo/PCL-Living-Fork/releases">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/DDZmumo/PCL-Living-Fork/refs/heads/codex/readme-calendar/docs/assets/calendar-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/DDZmumo/PCL-Living-Fork/refs/heads/codex/readme-calendar/docs/assets/calendar-light.svg">
    <img alt="PCL Living Fork 更新与提交日历" src="docs/assets/calendar-light.svg" width="100%">
  </picture>
</a>

</div>

## 开发者

<div align="center">

<a href="https://github.com/DDZmumo"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/assets/dev-ddzmumo-dark.svg"><source media="(prefers-color-scheme: light)" srcset="docs/assets/dev-ddzmumo-light.svg"><img src="docs/assets/dev-ddzmumo-light.svg" alt="DDZmumo - PCL-LF 主开发者" width="412"></picture></a>&nbsp;&nbsp;<a href="https://github.com/Hydrogen-Peroxide"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/assets/dev-hydrogen-peroxide-dark.svg"><source media="(prefers-color-scheme: light)" srcset="docs/assets/dev-hydrogen-peroxide-light.svg"><img src="docs/assets/dev-hydrogen-peroxide-light.svg" alt="过氧化氢 (@Hydrogen-Peroxide) - 协助开发者 / PCL-SE 主开发者" width="412"></picture></a>
<br />
<a href="https://github.com/CosmicComplier"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/assets/dev-cosmic-complier-dark.svg"><source media="(prefers-color-scheme: light)" srcset="docs/assets/dev-cosmic-complier-light.svg"><img src="docs/assets/dev-cosmic-complier-light.svg" alt="宇宙编译器 (@CosmicComplier) - 资源收藏、更新偏好、MMC 验收与整合包权限" width="412"></picture></a>

</div>

## 架构一览与对比

| 维度 | 官方 PCL | PCL Living Fork (PCLLF) | PCL-CE（.NET 10 版） |
| --- | --- | --- | --- |
| **语言与运行时** | `VB.NET` + 少量 C# / `.NET Framework 4.8` | 全量 `C#` / `.NET 10`（含旧版升级交接桥，旧 VB 已归档） | 全量 `C#` / `.NET 10` |
| **界面形态** | 原生 WPF 控件与动效 | **现代磨砂工作台 + 经典 PCL 界面双壳热切换**，支持深浅色、视频壁纸与音频可视化 | WPF，部分页面引入 MVVM 与界面服务抽象 |
| **核心工程结构** | 主程序、`PCLCS`、`MeloongCore` | `Main`、`Core`、`WPF.Core`、`Presentation`、`PCLLF.Classic`、`PCLLF.MMCC.Core`、`PCLLF.Agent.Core`、`PCLLF.WorldPreview.Core`、`PCLLF.WorldPreview.Wpf`、`SchematicKit`、`MeloongCore.Shared` | 主程序、`PCL.Launcher.Core`、`PCL.Core.Wpf`、`PCL.Core` |
| **数据与配置契约** | `Setup.ini` 与注册表 | 完整兼容原有 `Setup.ini` 与游戏目录；微软登录以 `_LF` 独立注册表键隔离 | 自建 IoC、JSON/YAML 配置体系与独立 Profile 模型 |
| **演进重心** | 官方主线与快照特性 | **数据/手感兼容 + 装包排雷、2D/3D 世界与投影预览、可选内置 Agent、还原点备份、独立日志与双界面闭环** | 基础设施抽离、核心/UI 严格解耦与社区化扩展 |

## 自行编译

需要 **.NET 10 SDK** 与 Windows Desktop / WPF 工具链（若需构建旧版兼容交接 EXE，还需 Visual Studio / Build Tools 的 MSBuild 与 .NET Framework 4.8 编译工具）。在 Windows PowerShell 中运行：

```powershell
git submodule update --init --recursive
dotnet restore .\PCL-Living-Fork.Modern.slnx
.\scripts\Build-Release.ps1 -Slim
```

- 本机构建默认显示 `dev_edition`；公开发布需显式传入 `-Slim` 与 `-OfficialRelease`。
- 源码不含实际 Client ID / API Key，本地可通过环境变量 `PCL_MS_CLIENT_ID`、`PCL_CURSEFORGE_API_KEY` 在构建时加密嵌入。
- 地图/投影所需的原生与区块生成组件已随仓库预置嵌入，常规编译无需 Zig / VC++ / JDK 工具链；本地回归检查入口为 `python scripts/Test-LocalCi.py`。
- 更多工程文档：[现代构建与测试](docs/BUILDING_MODERN.md) · [Core 与 WPF 架构边界](docs/ARCHITECTURE.md) · [WPF 工作台设计](docs/GLASS_UI.md) · [模组依赖检查](docs/MOD_DEPENDENCY_CHECKS.md) · [离线皮肤库](docs/SKIN_LIBRARY_BACKEND.md) · [公开发布约定](docs/PUBLISHING.md) · [外观与更新通道](docs/theme-and-update-channels.md)

## Code signing policy · 代码签名与隐私

[代码签名政策](docs/CODE_SIGNING.md)说明审批人员、签名范围和核验方式。正式签名仍在申请中，已完成的测试签名仅用于验证构建流程。请以各版本的发布说明和文件签名为准。

下载前请阅读[隐私政策](docs/PRIVACY.md)。自动检查更新和启动前模组依赖检查默认开启，可分别在「设置 → 更新」和启动选项中关闭。隐私问题请联系 [ddzmumo@qq.com](mailto:ddzmumo@qq.com)，请勿在公开 Issue 中提交令牌或未经处理的私人日志。

## 来源与许可

- **原作与上游**：原作作者为 **龙腾猫跃** 及 PCL 原项目贡献者，原作版权归 **成都瓜皮龙科技有限公司** 所有。本项目以 [Plain Craft Launcher (PCL)](https://github.com/Meloong-Git/PCL) `2.14.0.0` 为起点独立演进。
- **同源迁移参考**：在完成全量 **C# / .NET 10** 现代化迁移与部分兼容实现的过程中，参考了 [PCL-CE (PCL Community Edition)](https://github.com/PCL-Community/PCL-CE) 的工程示例与局部结构，感谢 **PCL-Community** 及各位贡献者的开源付出。
- **皮肤库参考**：新版 WPF 皮肤库参考了[过氧化氢（@Hydrogen-Peroxide）](https://github.com/Hydrogen-Peroxide) 的独立项目 [Symbio Skin Library](https://github.com/Hydrogen-Peroxide/Sybmio-Skin-Library)。该项目采用 [Mozilla Public License 2.0（MPL-2.0）](https://github.com/Hydrogen-Peroxide/Sybmio-Skin-Library/blob/main/LICENSE)。
- **PCLSE 协力**：感谢 [PCL Symbio Edition（PCLSE）](https://github.com/Hydrogen-Peroxide/PCL-Symbio-Edition) 开发者协助实现投影文件解析和初版 3D 预览（详见 [SchematicKit 引入记录](https://github.com/DDZmumo/PCL-Living-Fork/commit/09085cea99dde87502df9b8a636951ee146d311b)）。
- **许可范围**：PCLLF 确认原创的独立源码采用 **[Mozilla Public License 2.0（MPL-2.0）](LICENSE)**，覆盖范围见 [文件清单](licenses/MPL-COVERED-FILES.txt)。PCL 继承代码、混合来源及第三方组件完整保留各自署名与许可，详见 [原 PCL 许可](LICENCE)、[来源与版权声明](NOTICE.md)、[第三方声明](THIRD-PARTY-NOTICES.md) 与 [许可审计](docs/licensing-audit.md)。

<div align="center">

[上游 PCL](https://github.com/Meloong-Git/PCL) ·
[PCL-CE](https://github.com/PCL-Community/PCL-CE) ·
[来源与版权声明](NOTICE.md) ·
[原 PCL 许可](LICENCE) ·
[爱发电支持原作者](https://meloong.com/afd/a/LTCat)

</div>
