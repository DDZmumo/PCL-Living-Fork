# ModernOnly 预览包安装、升级和回退

预览程序和稳定 WPF 可以并存。首次运行前可把 `PCLLF_PREVIEW_HOME` 设为临时目录的绝对路径。自己选择的外部游戏目录仍会被实际读写。升级和回退程序前请退出启动器、游戏和辅助进程，另行备份要操作的实例。

## 选择包

| 平台 | 文件 | 环境 |
| --- | --- | --- |
| Linux x64 | `PCLLF-linux-x64.tar.gz` | 自带 .NET 10，需 glibc 发行版和图形会话。默认 X11 或 XWayland，原生 Wayland 加 `--wayland` |
| Windows x64 | `PCLLF-win-x64-preview-standalone.zip` | 自带 .NET 10 |
| Windows x64 | `PCLLF-win-x64-preview.zip` | 需本机提供 .NET 10 |
| macOS arm64 | `PCLLF-osx-arm64-preview-app.tar.gz` | 自带 .NET 10 的本地测试应用包，未做发行签名和公证 |
| macOS arm64 | `PCLLF-osx-arm64-preview.tar.gz` | 便携开发包，使用 `dotnet PCLLF.Desktop.MacOS.dll`，不交给安装脚本 |

从可信构建取得程序包、对应的 `SHA256SUMS*` 和 `install.py`。哈希用于发现传输出错，不能证明来源。先核对来源和校验值，不要直接运行来历不明的脚本。以下命令适用 Python 3.10 及以上版本，在仓库的 `src/Avalonia` 或独立工具目录执行。脚本只处理本地文件，不下载、启动或替换正在运行的进程。

```sh
python3 install.py install /path/to/PCLLF-linux-x64.tar.gz --sha256 <可信的64位SHA256>
python3 install.py verify
python3 install.py integrate
```

`<可信的64位SHA256>` 表示替换为校验文件第一列，移除尖括号。Windows 使用 `py -3` 代替 `python3`，并选择对应的 zip。可在子命令前添加 `--root "/独立程序目录"`，后续操作保持同一参数。不要把程序安装到游戏、配置或备份目录。

- Linux 安装在 `$XDG_DATA_HOME/pcllf-preview-app`，默认 `~/.local/share/pcllf-preview-app`。可直接运行 `current/PCLLF.Linux`。需要应用菜单时执行 `integrate`，原生 Wayland 可用 `integrate --wayland`。没有桌面数据库工具时可能需要重新登录桌面。SDL2 用于内置音频，libsndfile 扩展解码格式。Secret Service 需要 libsecret 和已解锁的用户密钥环。
- Windows 安装在 `%LOCALAPPDATA%\PCLLF\PreviewApp`，打开 `current\PCLLF.Desktop.Windows.exe`。`integrate` 为当前用户登记预览协议与整合包的「打开方式」，不更换默认应用。便携解压启动无需登记。
- macOS 安装在 `~/Applications/PCLLF Preview`。可从 Finder 打开 `PCL Living Fork Preview.app` 或直接执行 `Contents/MacOS/PCLLF.Desktop.MacOS`。应用包声明 URL 与文档类型。当前仅供本地测试，系统拒绝时停止并检查来源和签名。公开分发还需发行方完成签名、公证和真机验证。
- `pcllf-preview://open/` 后只接受 `home`、`instances`、`java`、`tasks`、`settings`、`help`。打开本地 `.mrpack` 会进入安装确认，收到链接不会自动启动游戏、运行脚本或改变实例。

## 更新与故障恢复

通过安装器启动的同一份程序可同时使用多个独立配置。程序、脚本和视频工作进程运行期间共享安装目录锁，安装器需要独占该锁才可操作。退出所有相关进程后再执行命令。切换中断时先执行 `verify`，不要直接运行 `versions` 中的副本。旧包或手动解压的副本可能没有这项保护。

1. 同一目录再次执行 `install`，传入新包及其校验值。安装器先在目标磁盘暂存并校验内容。当前程序目录切换成功后才提交安装记录，历史版本保留在 `versions` 中。留足压缩包、新程序和历史版本的磁盘空间。
2. 更新后无法启动时，在程序外执行 `python3 install.py rollback`。切换中断时先用 `verify` 自动恢复上次已提交版本。若存储设备断开或权限不足，先恢复可用性，不要手动覆盖安装记录或删除历史版本。
3. `python3 install.py uninstall` 验证并删除受管理的程序和历史版本，移除本安装创建的桌面登记。发现新增或已改动的文件时停止，先把个人文件移到程序之外。保留用户数据和安装锁文件。移除系统凭据需在卸载前到账号或模型设置操作。
4. 便携包可并排解压到新的空目录，核对后再启动。退回时退出预览并用旧目录或原 WPF 入口。系统包管理器安装的版本沿用原渠道。这里的回退只切换程序，不撤销对游戏目录、存档或整合包的操作。

## 构建与依赖核对

在仓库根目录运行，使用 Python 3.10+ 和 [.NET 10 SDK](../../../global.json)。版本策略从稳定版 10.0.100 开始，在已安装的 10.0 功能区间中选最新版本。本地验证使用 10.0.405。CI 按运行记录给出 SDK。Avalonia 版本在 [Directory.Build.props](../Directory.Build.props) 固定为 12.2.2。保留仓库固定的 MeloongCore 子模块版本。

```sh
git submodule update --init --recursive
dotnet --version
dotnet restore src/Avalonia/PCLLF.Avalonia.slnx --source https://api.nuget.org/v3/index.json
dotnet build src/Avalonia/PCLLF.Avalonia.slnx -c Release --no-restore
python3 src/Avalonia/package.py --rid win-x64 --windows-self-contained
python3 src/Avalonia/package.py --rid linux-x64
python3 src/Avalonia/package.py --rid osx-arm64 --macos-app
python3 scripts/Check-Licenses.py
```

可按需求只选一个 RID。直接运行 `python3 src/Avalonia/package.py` 会同时生成三份常规预览包，并检查跨平台共享程序集是否一致。每个压缩包旁有对应的 `*.dependencies.json`，包含宿主、实际 SDK、压缩包哈希、宿主依赖文件哈希、运行时项目、NuGet 名称与版本、引用关系、包哈希和许可位置。传入 `--published` 仅核对现成目录时 SDK 记为 `null`。检查宿主条目的 `dependencies` 可看到直连依赖，继续沿名称查询就是传递依赖。仓库直接引用的 DLL 会按 `reference` 标记。`preview.json` 另列逐文件 SHA-256，涵盖原生桥和非 NuGet 文件。检查单个发布目录可用 `python3 scripts/Check-Licenses.py --deps <宿主.deps.json>`。保留包内的 `licenses`，包括[字体条款](../../../licenses/HarmonyOS-Sans.txt)及自包含包实际 SDK 带入的 .NET 声明。组件有登记不等于[六项历史证据](../../../docs/licensing-audit.md)已经补齐。

每个独立输出目录均需 `-p:PCLLFPortablePreview=true`，确保只携带对应的种子预测库。复核已有发布目录可使用 `--published <包含各RID目录的根目录>`。输出在 `src/Avalonia/artifacts`。每个包内的 `preview.json` 记录平台、通道、包型和逐文件 SHA-256，`*.deps.json` 提供托管依赖清单。已装包的配置根目录和应用内的诊断入口见随包 README。

### 在目标系统复测已打的包

先准备当前系统的预览包及同目录的校验和与依赖清单。Windows 需要普通版和自包含版两种，macOS 使用 `--macos-app` 产物。在图形会话下从仓库根目录运行 `python3 tests/Avalonia/Scripts/check_package.py linux-x64`，按当前系统替换为 `win-x64` 或 `osx-arm64`。脚本在临时目录安装、唤起和卸载。Linux 需 X11 和 `xwininfo`。

以下两项仅在需要复测对应流程时追加，均会使用 `dotnet test --no-build`，先执行一次 `dotnet build tests/Avalonia/Backend -c Release`。

- `--bundles` 检查[三种导出](BUNDLES.md)，同时打开两个随包程序并验证配置隔离，不安装实际游戏。
- `--skin` 需要 `JAVA_HOME` 指向完整 JDK 21，检查离线外观工作进程、回环纹理与 Prism 的试玩启动参数。

### 系统边界

| 目标 | 可复现的环境 | 仍需单列 |
|---|---|---|
| Windows x64 | 预览面向 Windows 10/11 桌面。CI 为 Windows Server 2025 build 26100 x64。普通包需要 Microsoft.NETCore.App 10.0，独立包随附运行时 | 具体最低可用 Win10 构建号尚未通过逐版本实测。系统磨砂、Media Foundation 和 D3D11 各自探测能力。未发 x86、ARM64 原生包 |
| Linux x64 | Debian 13、Ubuntu 24.04 的 glibc 环境。默认 X11/XWayland，另可选原生 Wayland | musl、ARM64、其他桌面与驱动组合未覆盖 |
| macOS arm64 | macOS 15.8.3 原生窗口，需图形登录会话 | 未覆盖更早系统、Intel 或其他版本。本地应用包未签名公证 |

系统维护范围以 [.NET 10 官方清单](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md) 为前提。厂商生命周期、可启动和功能实测分别记录。禁止依赖 WPF 用户安装目录或本机额外安装的字体。
