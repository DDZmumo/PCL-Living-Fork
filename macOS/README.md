<div align="center">

<a href="../README.md"><picture><source media="(prefers-color-scheme: dark)" srcset="../docs/assets/pcllf-preview-dark.svg"><img src="../modern/Main/Images/Branding/PCLLF.svg" alt="PCL Living Fork" width="88" height="88"></picture></a>

# PCL Living Fork · macOS

**「我只有 Mac，也想用 PCL，怎么办呀 😭」**

那就把 PCLLF 搬到 Mac 上来！(｡•̀ᴗ-)✧

在 M 系列 Mac 上启动 Minecraft Java 版，现代工作台和经典界面都在。

<kbd>Apple Silicon · M 系列</kbd>　<kbd>macOS 13+</kbd>　<kbd>1.8.3 测试版</kbd>

[上手指南](Guide.txt) · [自己编译](#自己编译) · [实测记录](QA.md) · [反馈问题](https://github.com/DDZmumo/PCL-Living-Fork/issues/new/choose)

</div>

## 第一次在 Mac 上启动

> [!NOTE]
> 这里放的是源码。在 [Releases](https://github.com/DDZmumo/PCL-Living-Fork/releases) 的附件里，找文件名以 **`macOS-arm64.dmg`** 或 **`macOS-arm64.app.zip`** 结尾的文件。`-source.zip` 是源码包。没看到 Mac 安装包？可以等后续发布，或者[自己编译](#自己编译)。

1. **把启动器拖进「应用程序」。** 打开 `.dmg`，把左边的 PCLLF 拖到右边的 Applications。拿到 `.app.zip` 的话，先解压，再把 `PCLLF.app` 拖进去。测试包暂未通过 Apple 公证，若系统拦截，请保留安全设置。
2. **选个版本。** 按 <kbd>⌘</kbd> + <kbd>2</kbd> 打开「下载」，在「原版游戏」挑一个喜欢的版本。想装模组？展开版本卡片就能选兼容的 Fabric、Forge 或 NeoForge。已经有游戏目录的话，也可以从「版本选择」里添加，记得先备份存档。
3. **让 Java 对上号。** 打开「设置 → Java」，优先选 ARM64 运行时。比如 1.20.1 用 Java 17，1.21.11 用 Java 21。开启自动获取后，启动器会先找本机已有的 Java。
4. **选好账号，出发！** 按 <kbd>⌘</kbd> + <kbd>7</kbd> 打开「账号与皮肤库」。在已配置登录的版本里，选「正版 → 添加正版账号」，按提示在 Microsoft 网页完成授权。回到「启动」选好实例，按 <kbd>⌘</kbd> + <kbd>Return</kbd> 启动游戏。

应用自带 .NET 运行时，游戏本体和 Java 需要另行获取。游玩完整版需要 Minecraft Java 版游戏权益，未验证正版账号时只能试玩。

## 「我熟悉的那排按钮去哪了？」

第一次打开是 **现代工作台**。六个入口在左边，点头像上方的小箭头就能展开文字。习惯顶部横栏？按 <kbd>⌘</kbd> + <kbd>,</kbd> 打开设置，在「个性化 → 界面样式」选 **经典界面**。两套界面共用账号、实例和下载任务，下载到一半也能切。

| 想做什么 | 在 Mac 上这样试试 |
| --- | --- |
| 让壁纸透出一点颜色 | 在「设置 → 个性化 → 基础」打开 **macOS 原生毛玻璃**，再调低一点面板不透明度。系统开启「降低透明度」或「增强对比度」时会暂停毛玻璃。 |
| 换了皮肤，头像还是旧的 | 在正版账号页点「刷新皮肤」。启动页会用当前角色的脸，连帽子那层也一起带上。 |
| 下载到一半断网了 | 重新选择相同的版本和加载器，已下载完整且校验通过的文件可以复用。单个没下完的文件会重新下载。 |
| 一键切换昼夜 | 按 <kbd>⌘</kbd> + <kbd>⇧</kbd> + <kbd>D</kbd> 切换启动器的日夜外观。想跳过游戏里的夜晚，还是得找张床。 |

### 进世界前，先挑个地方安家

打开「更多 → 种子探索器」，填上种子、选好版本，点「生成」。把光标移到看中的山谷，用鼠标滚轮或触控板双指捏合来缩放。继续放大，俯视图会自动切进 **3D**。

按住左键拖动地图，按住 <kbd>Shift</kbd> 再拖动就能绕着山看。转晕了？点一下地图，按 <kbd>N</kbd> 回到朝北。种子预览显示的是估算地形，具体方块以游戏为准。

## 你可能还想问

<details>
<summary><b>存档在哪儿？换 Mac 前该备份什么？</b></summary>

在 Finder 里按 <kbd>⌘</kbd> + <kbd>⇧</kbd> + <kbd>G</kbd>，粘贴 `~/Library/Application Support/PCL Living Fork/`。

默认游戏目录是 `.minecraft/`，日志在 `logs/`，自动下载的 Java 在 `runtime/`。如果你开了版本隔离或添加过外部目录，先选中实例，从菜单栏「游戏 → 打开游戏目录」找到它实际使用的 `saves/`。

换机前先退出游戏和启动器，备份上面的数据目录和另外添加的游戏目录。**实例还原点不能代替存档备份。** 克隆依赖其他版本的实例后，副本可能找不到原版客户端。先别删原实例，记得试启动一次副本。

</details>

<details>
<summary><b>下载卡住了，去哪里换源？</b></summary>

现代工作台里去「设置 → 下载与资源」，经典界面里去「设置 → 其他」。可以调整并发数和文件源。默认优先官方源，符合条件的文件在超时或失败后会尝试 BMCLAPI 镜像。账号登录和皮肤查询不走这个镜像。

已安装的实例缺少文件时，可以试试「实例设置 → 补全文件」。有些加载器依赖缺少校验值，补全时可能漏掉损坏的文件。

</details>

<details>
<summary><b>和 Windows 版有哪些差别？Intel Mac 能用吗？</b></summary>

目前只适配了 Apple Silicon。macOS 13 是最低部署目标，实际测试用的是 M3。当前 Mac 测试版的[应用版本号](Info.plist)是 1.8.3，功能进度和 Windows 版有差别。

优先支持带有 ARM64 原生库的较新 Minecraft Java 版本。部分旧版本、OptiFine 和 LiteLoader 的自动安装还不完整。外置登录、LivingAgent 和 Windows 专属功能暂未接入。CurseForge 通过浏览器打开。Microsoft 登录全流程和跨设备联机仍待实测，具体版本和测试范围见 [QA.md](QA.md)。

</details>

## 自己编译

<details>
<summary><b>从 GitHub 源码到 PCLLF.app</b></summary>

[CoreHost](CoreHost/) 接入 PCLLF 的 .NET 核心，[Classic](Classic/) 用 SwiftUI 和 AppKit 实现两套界面，[Platform](Platform/) 负责 Java、下载、账号和实例管理。

在 M 系列 Mac 上准备好 Xcode 命令行工具（Swift 6 和 macOS SDK）、ARM64 版 .NET 10 SDK、JDK 17 或更高版本，以及 Python 3。第一次还原 NuGet 依赖需要联网。

在准备放源码的目录里执行下面两行。`--recurse-submodules` 会一起取回 MeloongCore，直接点 GitHub 的「Download ZIP」会缺少这个子模块。

```bash
git clone --branch mac-support --single-branch --recurse-submodules https://github.com/DDZmumo/PCL-Living-Fork.git
cd PCL-Living-Fork/macOS
```

已有仓库的同学，切到 `mac-support` 后在仓库根目录运行 `git submodule update --init --recursive`，再进入 `macOS/`。如果用的是随 Mac 安装包提供的 `-source.zip`，解压后直接进入其中的 `macOS/` 即可。

**需要 Microsoft 登录？** 默认源码构建仅提供试玩。构建前，在当前终端把 `PCLLF_CLIENT_ID` 设为你获准使用的 Microsoft 公共客户端 ID。请勿把应用密钥、个人令牌或验证码写进项目。

```bash
export BUILD_DIR="$(mktemp -d "${TMPDIR:-/private/tmp}/PCLLF.XXXXXXXX")"
./build.sh test
./build.sh release
./Tools/verify.sh "$BUILD_DIR/PCLLF.app"
printf '应用位置：%s\n' "$BUILD_DIR/PCLLF.app"
```

终端最后会显示应用所在的临时目录。验证通过后，把 `PCLLF.app` 复制到「应用程序」即可。要继续打包或预览，请在同一终端操作。

</details>

<details>
<summary><b>想看看界面，或者跑一遍交互测试？</b></summary>

沿用上面的 `BUILD_DIR`，在 `macOS/` 里运行。预览版用模拟实例和临时数据，只截取启动器自己的窗口内容。

```bash
./build.sh capture
export PCLLF_PREVIEWS="$BUILD_DIR/previews"
PCLLF_SHELLS=1 "$BUILD_DIR/PCLLFPreview.app/Contents/MacOS/PCLLF"
```

去 `$PCLLF_PREVIEWS` 看截图。也可以把最后一行的 `PCLLF_SHELLS=1` 换成 `PCLLF_INTERACTION_CHECK=1`、`PCLLF_MAP_CHECK=1` 或 `PCLLF_GLASS_CHECK=1`，分别检查导航、地图或毛玻璃效果。

</details>

<details>
<summary><b>制作 DMG 和 ZIP</b></summary>

先完成上面的 release 构建。打包使用 Python 3.11 或更新版本，依赖只装在虚拟环境里。

```bash
python3 -m venv "$BUILD_DIR/packaging"
source "$BUILD_DIR/packaging/bin/activate"
python3 -m pip install --only-binary=:all: --require-hashes -r Tools/requirements-dmg.txt
./package.sh
```

默认输出在 `$BUILD_DIR/packages/`，包含 DMG、应用 ZIP、源码 ZIP、使用说明和 `SHA256SUMS.txt`。重新打包时可用 `OUTPUT_DIR` 指定另一个空目录。

本地构建默认使用临时签名。公开分发前，设置自己的 `PCLLF_BUNDLE_ID` 和 `SIGN_IDENTITY`，用 Developer ID Application 证书重新构建、打包，完成签名、公证和票据装订后再生成最终校验值。可用 [verify.sh](Tools/verify.sh) 的 `--signed` 和 `--distribution` 分别检查应用签名及公证状态。

</details>

---

遇到问题？来 [Issues](https://github.com/DDZmumo/PCL-Living-Fork/issues/new/choose) 留下芯片型号、macOS 版本、游戏版本、Java 版本、加载器和复现步骤。附日志前记得遮住用户名、个人路径、IP、房间码和登录信息。

感谢龙腾猫跃与 [PCL 原项目](https://github.com/Meloong-Git/PCL) 的贡献者，也谢谢每一位帮忙在 Mac 上试跑、提问题的玩家。

**PCL Living Fork** · [DDZmumo](https://github.com/DDZmumo) 与项目贡献者　｜　**macOS 适配负责人** · [Pumivicteap](https://github.com/pumivicteap)

[支持原作者](https://meloong.com/afd/a/LTCat) · [项目许可](../LICENCE) · [来源与署名](../NOTICE.md) · [Mac 版组件说明](Notices/README.txt)
