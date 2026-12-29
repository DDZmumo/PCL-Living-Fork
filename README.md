<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/neuro-brand-dark.png">
  <img src="docs/assets/neuro-brand-light.png" width="336" alt="PCLLF × Neuro-sama">
</picture>

# Neuro-sama Special Version

**欢迎加入蜂群计划。** 和 Neuro、Evil 一起打开 Minecraft。

[![Edition](https://img.shields.io/badge/Neuro--sama-V1.0-B83964?style=flat-square)](https://github.com/DDZmumo/PCL-Living-Fork/releases?q=neuro-v)
[![PCLLF](https://img.shields.io/badge/PCLLF-1.8.4-247D8B?style=flat-square)](https://github.com/DDZmumo/PCL-Living-Fork/tree/main)
[![Platform](https://img.shields.io/badge/Windows_x64-.NET_10-615577?style=flat-square)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![特别版 CI](https://github.com/DDZmumo/PCL-Living-Fork/actions/workflows/build.yml/badge.svg?branch=NeurosamaTheme&event=push)](https://github.com/DDZmumo/PCL-Living-Fork/actions/workflows/build.yml?query=branch%3ANeurosamaTheme)

[特别版发布页](https://github.com/DDZmumo/PCL-Living-Fork/releases?q=neuro-v) · [安装与更新](#安装与更新) · [Neuro Music](#neuro-music) · [主题素材](modern/NeuroAssets/README.md) · [自行编译](#自行编译) · [反馈问题](https://github.com/DDZmumo/PCL-Living-Fork/issues/new/choose)

</div>

这是 [PCL Living Fork](https://github.com/DDZmumo/PCL-Living-Fork/tree/main) 的双子主题分支，面向 Minecraft Java 版玩家。Neuro 和 Evil 住在同一个工作台里，带来两套动态壁纸、会互动的桌宠和独立的音乐页。实例管理、资源中心、模组星图、存档备份和陶瓦联机也都保留了下来。

<table>
  <tr>
    <td width="50%" align="center"><a href="docs/assets/neuro-packed-composition.png"><img src="docs/assets/neuro-packed-composition.png" alt="你的构成预设实机界面，启动卡片靠右，粉蓝小窗漂浮在窗口边缘" width="100%"></a><br><b>你的构成</b><br><sub>小窗飘出边框，启动卡片靠右</sub></td>
    <td width="50%" align="center"><a href="docs/assets/neuro-packed-machine.png"><img src="docs/assets/neuro-packed-machine.png" alt="Machine Love 预设实机界面，彩带环绕在窗口两侧，启动卡片靠左" width="100%"></a><br><b>Machine Love</b><br><sub>彩带掠过桌面，启动卡片靠左</sub></td>
  </tr>
</table>

## 安装与更新

1. 在 Windows x64 上安装 [.NET 10 桌面运行时（x64）](https://dotnet.microsoft.com/download/dotnet/10.0)。动态场景还需要 [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。
2. 在[特别版发布页](https://github.com/DDZmumo/PCL-Living-Fork/releases?q=neuro-v)查找以 `neuro-v` 开头的版本。可以下载 EXE，也可以下载体积更小的 ZIP，解压后得到同一个程序。如果还没有发布附件，可以[从源码构建](#自行编译)。
3. 将程序放进可写目录并运行。**壁纸、立绘、桌宠和插画都在 EXE 里**，无需另装 Steam、Wallpaper Engine 或下载素材包。首次打开时，选择「开始引导」即可跟随高亮框找到音乐页和两套预设。

> [!NOTE]
> 特别版与普通版共用 GitHub 仓库，更新通道和新手引导进度相互独立。「检查更新」只接收 Neuro-sama Special Version，不会切换到普通正式版或预发布版。原有账号和游戏目录沿用 PCLLF 的设置。

## 双子壁纸

在 **设置 → 个性化 → 背景** 中点选预览卡。切换时，当前壁纸淡出，双齿轮转动，新场景与悬浮装饰依次出现。其他界面仍可见。

- [《你的构成》](https://steamcommunity.com/sharedfiles/filedetails/?id=3853784226) 的小窗跟随鼠标移动，靠近侧栏时会退到按钮后面。[《Machine Love》](https://steamcommunity.com/sharedfiles/filedetails/?id=3523482736) 的彩带会飘出窗口边缘。
- 使用自己的图片或视频时，可以选择启动卡片靠左或靠右。想让画面安静些，可以分别关闭「鼠标视差」和「双子桌宠」。开启性能模式后，动态背景会停在静态帧。
- 桌宠会在主页散步、互动，也会跟着音乐的节奏动。将鼠标停在侧栏插画上可查看画师 ID，单击即可复制原帖链接。
- 独立启动日志窗口使用预设的静态背景，滚动区中央保留淡色 Neuro-sama 水印。

## Neuro Music

点击竖栏的音符，按 **Neuro、Evil、合唱、原创曲** 浏览。双击曲目开始播放，点爱心加入收藏，也可以把喜欢的歌放进自己的歌单。

| 想做什么 | 在哪里操作 |
| --- | --- |
| 播放本地歌曲 | 沿用 `PCL\Musics`，或点「添加音乐」选择文件。把同名 `.lrc` 放在歌曲旁即可显示同步歌词。 |
| 浏览在线曲库 | 手动开启「在线曲库」。匹配到本地文件时优先播放本地版本。下载图标会打开对应的 [NeuroKaraoke](https://neurokaraoke.com/) 曲目页，已在本地的歌曲可以直接定位。 |
| 调整播放和存储 | 左侧「音乐设置」可调整播放模式、音量、频谱和游戏启动时的播放行为，也能选择下载目录、管理回听缓存与最近播放。 |
| 管理右下角播放器 | 加载时进度条从左往右扫过。下箭头收起播放器并继续播放，`×` 停止播放并释放音频资源，再次点歌即可打开。 |

在线曲库默认关闭。关闭时音乐模块不请求在线曲库。仓库不包含歌曲音频，当前支持本地 LRC 歌词。

## 自行编译

使用 Windows x64、PowerShell 7.2 或更高版本，以及 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。在仓库根目录执行以下命令。

```powershell
git submodule update --init --recursive
.\scripts\Build-ModernRelease.ps1 -Configuration Release -NeuroScene -Slim -OutputPath .\artifacts\NeuroTheme\Release
```

输出目录是 `artifacts\NeuroTheme\Release`。`-NeuroScene` 启用特别版，`-Slim` 使用系统安装的 .NET 桌面运行时。需要微软登录或 CurseForge 服务时，请在自己的构建环境中配置 `PCL_MS_CLIENT_ID` 和 `PCL_CURSEFORGE_API_KEY`，不要将凭据提交到仓库。

<details>
<summary>维护者 · 区分本地预览与正式构建</summary>

上面的命令保留右下角的开发构建信息。用下面的命令向全新的输出目录打包，可同时得到 EXE、Windows x64 ZIP 和 `SHA256SUMS.txt`。ZIP 里只有同一个 EXE，解压后即可运行。`-OfficialRelease` 会隐藏右下角的构建信息，「关于」和「更新」页仍显示特别版版本与 PCLLF 内核版本。

```powershell
.\scripts\Build-NeuroRelease.ps1 -OfficialRelease -OutputPath .\artifacts\NeuroTheme\Official
```

同一版本的标签、标题和文件名必须匹配。例如 `neuro-v1.0`、`Neuro-sama Special Version V1.0` 和 `PCL-Living-Fork-neurosamasp-1.0.exe`。校验文件为 `SHA256SUMS.txt`，版本说明见对应的 [GitHub Release](https://github.com/DDZmumo/PCL-Living-Fork/releases?q=neuro-v)。

</details>

### 主题素材

正式构建和本地预览均从[素材目录](modern/NeuroAssets/README.md)读取两套无声动态场景、桌宠、立绘和插画。构建时按[文件清单](modern/NeuroAssets/Contents.props)逐一验证 SHA-256，最终随单文件 EXE 分发。常规编译无需安装 Steam、Wallpaper Engine 或 FFmpeg，也无需设置壁纸路径。

首次播放《你的构成》时，系统视频解码器需要一个本地文件。启动器只将约 3.2 MB 的无声视频缓存到 `%LOCALAPPDATA%\PCL Living Fork\NeuroScene\Video`，随后复用。两份完整场景与桌宠、插画直接从程序读取。

维护者如需验证原始创意工坊文件，可单独使用[外置场景测试脚本](scripts/Build-NeuroScenePreview.ps1)。它使用独立的测试目录，不能替代上面的发布命令。

## 反馈与项目文档

遇到问题，请在[本仓库提交 Issue](https://github.com/DDZmumo/PCL-Living-Fork/issues/new/choose)，注明特别版版本、壁纸预设和复现步骤。附上 `PCL\LF_log*.txt` 或导出的运行栈之前，请先检查并遮盖个人信息。也可以加入 [QQ 交流群](https://qm.qq.com/q/MX1RivlHeE)。

- [现代工作台的构建和测试](docs/BUILDING_MODERN.md) · [界面架构](docs/GLASS_UI.md) · [模组依赖检查](docs/MOD_DEPENDENCY_CHECKS.md) · [MMC 兼容范围](docs/mmc-compatibility-scope.md)
- 使用可选的 LivingAgent 时，发送的消息、附件和已确认的诊断报告会传给所选模型服务。请勿公开 `agent-config.json`。

## 双子主题鸣谢

- [Vedal AI](https://vedal.ai/) 和 Neuro-sama 社区。Neuro-sama、Evil Neuro 的角色形象及相关标志归各自权利人所有。本项目为独立同人作品。
- 壁纸原画 [@lingyouzzz](https://x.com/lingyouzzz)，动态制作 [@_shinbaru](https://x.com/_shinbaru)。感谢两套作品的参与者。
- 桌宠采用 [NeurolingsCE-Qt](https://github.com/qingchenyouforcc/NeurolingsCE-Qt) 社区的 [Neuron 与 Eviling 素材](https://github.com/qingchenyouforcc/NeurolingsCE-Mascots-Staging)，感谢 Paccha、@promote.、@dalekcraft 与 qingchenyouforcc。启动器用 WPF 实现互动。
- 动态场景使用 [WebWallGL](https://github.com/oneincase/webwallgl)、WebView2、K4os.Compression.LZ4 和 FFmpeg。感谢 [NeuroKaraoke](https://neurokaraoke.com/) 提供曲库服务。
- 启动画面中的双子和无人机插画由 GPT Image 生成。侧栏插画的画师、原帖及其他素材来源列在启动器的 **更多 → 关于与鸣谢** 和[主题鸣谢清单](modern/Main/NeuroScene/NeuroCredits.cs)中。

## 开发者

<div align="center">

<a href="https://github.com/DDZmumo"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/assets/dev-ddzmumo-dark.svg"><source media="(prefers-color-scheme: light)" srcset="docs/assets/dev-ddzmumo-light.svg"><img src="docs/assets/dev-ddzmumo-light.svg" alt="DDZmumo - PCL-LF 主开发者" width="412"></picture></a>&nbsp;&nbsp;<a href="https://github.com/Hydrogen-Peroxide"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/assets/dev-hydrogen-peroxide-dark.svg"><source media="(prefers-color-scheme: light)" srcset="docs/assets/dev-hydrogen-peroxide-light.svg"><img src="docs/assets/dev-hydrogen-peroxide-light.svg" alt="过氧化氢 (@Hydrogen-Peroxide) - 协助开发者 / PCL-SE 主开发者" width="412"></picture></a>
<br />
<a href="https://github.com/CosmicComplier"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/assets/dev-cosmic-complier-dark.svg"><source media="(prefers-color-scheme: light)" srcset="docs/assets/dev-cosmic-complier-light.svg"><img src="docs/assets/dev-cosmic-complier-light.svg" alt="宇宙编译器 (@CosmicComplier) - 资源收藏、更新偏好、MMC 验收与整合包权限" width="412"></picture></a>

</div>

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
