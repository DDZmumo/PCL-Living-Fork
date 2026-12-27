<div align="center">

<img src="modern/Main/NeuroScene/Twins.png" width="360" alt="并肩的 Neuro 和 Evil，左边是青色蝴蝶结的 Neuro，右边是红色蝴蝶结的 Evil">

# PCL Living Fork × Neuro-sama

**Neuro-sama Special Version V1.0** · PCLLF 内核 1.8.4

欢迎加入蜂群计划。Neuro 和 Evil 在同一个启动器里等你。

[![Neuro](https://img.shields.io/badge/Neuro-7FDCE8?style=flat-square&labelColor=7FDCE8)](https://vedal.ai/)
[![Evil](https://img.shields.io/badge/Evil-FF98B3?style=flat-square&labelColor=FF98B3)](https://vedal.ai/)
[![Windows x64](https://img.shields.io/badge/Windows-x64-625A80?style=flat-square)](https://dotnet.microsoft.com/download/dotnet/10.0)

[特别版发布页](https://github.com/DDZmumo/PCL-Living-Fork/releases?q=neuro-v) · [双子壁纸](#双子壁纸) · [Neuro Music](#neuro-music) · [自行编译](#自行编译) · [反馈问题](https://github.com/DDZmumo/PCL-Living-Fork/issues/new/choose)

</div>

这是 [PCL Living Fork](https://github.com/DDZmumo/PCL-Living-Fork/tree/main) 的 **`NeurosamaTheme` 分支**，一款面向 Minecraft Java 版玩家的非官方同人特别版。它沿用 PCLLF 的实例管理、资源中心、模组星图、存档备份和陶瓦联机，使用现代 WPF 工作台。

## 第一次打开

1. 在 Windows x64 上安装 [.NET 10 桌面运行时（x64）](https://dotnet.microsoft.com/download/dotnet/10.0)。运行动态壁纸还需要 [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。
2. 在[特别版发布页](https://github.com/DDZmumo/PCL-Living-Fork/releases?q=neuro-v)查找 `neuro-vX.Y` 标签。V1.0 的程序名为 `PCL-Living-Fork-neurosamasp-1.0.exe`，不内置 .NET 运行时。若还没有对应附件，可以[从源码构建](#自行编译)。
3. 将 `NeuroScene` 素材目录放在程序旁，按下方说明配置本机壁纸。启动后，双子身后的无人机升空，黑影扫过画面，进入欢迎页。选「开始引导」就能跟着高亮框找到音乐页和壁纸预设。

> [!NOTE]
> 特别版与普通版共用 GitHub 仓库。特别版的「检查更新」只接收 `Neuro-sama Special Version VX.Y`，不会切换到普通正式版或预发布版。两版分别记录新手引导进度。账号、实例和其他偏好仍按 PCLLF 原有方式保存。

## 双子壁纸

打开 **设置 → 个性化 → 背景**，两张预览卡对应两套场景。切换时，原壁纸淡出，双齿轮转动，随后新场景和装饰依次出现。页面内容留在原位。

| 壁纸 | 画面细节 | 启动卡片 |
| --- | --- | --- |
| [《你的构成》](https://steamcommunity.com/sharedfiles/filedetails/?id=3853784226) | 粉蓝色小窗随鼠标移动，部分小窗会飘出启动器边缘。鼠标靠近侧栏时，小窗退到按钮后面。 | 右侧 |
| [《Machine Love》](https://steamcommunity.com/sharedfiles/filedetails/?id=3523482736) | 彩带从画面边缘飘出，透过磨砂卡片也能看到背景的变化。 | 左侧 |

- 换成自己的图片或视频后，可以单独选择启动卡片靠左或靠右。想让界面安静些，可以分别关闭「鼠标视差」和「双子桌宠」。
- 桌宠会在主页散步、互动，播放音乐时还会跟着节奏动。侧栏小窗里的插画可以悬停查看作者，单击复制来源。
- 独立启动日志窗口使用预设的静态背景，滚动区中央保留淡色 Neuro-sama 水印。

**壁纸文件保留在你自己的 Steam 库中。** 此分支适配上面两项创意工坊作品的特定版本。只有 EXE 时，启动器无法从中还原 `scene.pkg`。准备素材和更换 Steam 库位置的方法见[配置本地素材](#配置本地素材)。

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

上面的命令保留右下角的开发构建信息。制作正式包时额外传入 `-OfficialRelease`，隐藏版本角标、基线版本和构建时间。「关于」和「更新」页仍显示特别版版本与 PCLLF 内核版本。

```powershell
.\scripts\Build-ModernRelease.ps1 -Configuration Release -NeuroScene -Slim -OfficialRelease -OutputPath .\artifacts\NeuroTheme\Official
```

同一版本的标签、标题和文件名必须匹配。例如 `neuro-v1.0`、`Neuro-sama Special Version V1.0` 和 `PCL-Living-Fork-neurosamasp-1.0.exe`。校验文件为 `SHA256SUMS.txt`，版本说明见对应的 [GitHub Release](https://github.com/DDZmumo/PCL-Living-Fork/releases?q=neuro-v)。

</details>

### 配置本地素材

先通过 Wallpaper Engine 订阅并下载[《你的构成》](https://steamcommunity.com/sharedfiles/filedetails/?id=3853784226)。第二套[《Machine Love》](https://steamcommunity.com/sharedfiles/filedetails/?id=3523482736)可选。准备好 `tar`、支持 `libx264` 的 FFmpeg 和 WebView2，再运行下面的脚本。把第一行改成你的 Steam 库路径。

```powershell
$workshop = 'D:\SteamLibrary\steamapps\workshop\content\431960'
$scene = Join-Path $workshop '3853784226\scene.pkg'
.\scripts\Build-NeuroScenePreview.ps1 -ScenePackage $scene
Copy-Item -LiteralPath .\artifacts\NeuroTheme\WebWallGL\launcher\NeuroScene -Destination .\artifacts\NeuroTheme\Release -Recurse -Force
```

- 脚本会在同一创意工坊目录中查找 `3523482736\scene.pkg`。如果它位于另一个库，给脚本传入 `-MachineScenePackage` 和对应的完整路径。
- 首次准备素材时会联网获取 WebWallGL、桌宠和插画，并核对文件哈希。脚本会生成本地预览并运行窗口检查。`-Show` 打开的是测试窗口。
- 如果提示壁纸版本不匹配，请核对工坊 ID 与[脚本支持的版本](scripts/Install-NeuroPresets.ps1)。移动 Steam 库后重新运行脚本并复制素材目录，更新本机路径。
- `NeuroScene` 中的壁纸路径、缩略图、视频缓存和额外插画均在本机准备。请勿把含有个人路径的整个目录上传到公开仓库。

## 反馈与项目文档

遇到问题，请在[本仓库提交 Issue](https://github.com/DDZmumo/PCL-Living-Fork/issues/new/choose)，注明特别版版本、壁纸预设和复现步骤。附上 `PCL\LF_log*.txt` 或导出的运行栈之前，请先检查并遮盖个人信息。也可以加入 [QQ 交流群](https://qm.qq.com/q/MX1RivlHeE)。

- [现代工作台的构建和测试](docs/BUILDING_MODERN.md) · [界面架构](docs/GLASS_UI.md) · [模组依赖检查](docs/MOD_DEPENDENCY_CHECKS.md) · [MMC 兼容范围](docs/mmc-compatibility-scope.md)
- 使用可选的 LivingAgent 时，发送的消息、附件和已确认的诊断报告会传给所选模型服务。请勿公开 `agent-config.json`。

## 双子主题鸣谢

- [Vedal AI](https://vedal.ai/) 和 Neuro-sama 社区。Neuro-sama、Evil Neuro 的角色形象及相关标志归各自权利人所有。本项目为独立同人作品。
- 壁纸原画 [@lingyouzzz](https://x.com/lingyouzzz)，动态制作 [@_shinbaru](https://x.com/_shinbaru)。感谢两套作品的参与者。
- 桌宠采用 [NeurolingsCE-Qt](https://github.com/qingchenyouforcc/NeurolingsCE-Qt) 社区的 [Neuron 与 Eviling 素材](https://github.com/qingchenyouforcc/NeurolingsCE-Mascots-Staging)，感谢 Paccha、@promote.、@dalekcraft 与 qingchenyouforcc。启动器用 WPF 实现互动。
- 动态场景使用 [WebWallGL](https://github.com/oneincase/webwallgl)、WebView2、K4os.Compression.LZ4 和 FFmpeg。感谢 [NeuroKaraoke](https://neurokaraoke.com/) 提供曲库服务。
- 本页双子插画和启动画面的无人机插画由 GPT Image 生成。侧栏插画的画师、原帖及其他素材来源列在启动器的 **更多 → 关于与鸣谢** 和[主题鸣谢清单](modern/Main/NeuroScene/NeuroCredits.cs)中。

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
