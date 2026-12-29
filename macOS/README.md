# PCL Living Fork 的 macOS 工作台

本分支从 `main` 的 `c2802991` 开始。Mac 应用只提供现代工作台，沿用 Windows 新界面的六个入口和图标资源。窗口、菜单、材质、转场和权限交互由 SwiftUI 与 AppKit 实现。Windows 的界面工程不参与 Mac 构建。

## 使用

1. 在 Apple Silicon Mac 上打开 `PCLLF.app`。首次启动会建立独立的工作台目录。没有实例时，启动页的主按钮是「下载游戏」。
2. 选择现代原版或 Fabric，确认版本和名称。下载结束后，工作台选中新实例。打开「更多 → 任务中心」可看进度或取消。
3. 需要 Java 时，进入「设置 → Java」选择已有 JDK 或下载 Mojang 提供的 Apple Silicon 运行时。支持自动匹配和实例单独设置。
4. 使用启动面板左下角的四格按钮选择实例。齿轮只打开实例设置。查看收藏中的实例不会改变启动目标，返回时仍在收藏页。
5. 在「设置 → 游戏目录」选择含有 `versions` 的现有目录，或新建空目录。切换目录不搬动游戏文件。恢复世界会创建新存档，原世界保留。

「启动」管理当前玩家和启动目标。「下载」列出游戏版本和 Modrinth 资源。「收藏」保存实例和资源。「联机」提供服务器地址簿和有权限账号的 Quick Play。「设置」管理全局启动选项、Java、目录和外观。「更多」提供任务、日志和帮助。

可用 ⌘1 至 ⌘6 切换主导航，⌘O 选择实例，⌘Return 执行启动页主操作，⌘[ 返回。⌘⇧D 切换深浅色。系统的减少动态效果、降低透明度和增强对比度设置优先于应用内效果。

## 代码边界

- `Native/` 提供原生界面、窗口菜单、目录选择、钥匙串、进程生命周期和系统辅助功能适配。工作台偏好由 Swift 保存。导航状态与当前实例分别管理。
- `Core/Workbench.csproj` 引用主线 `modern/Core/PCLLF.Core.csproj`，复用 PCLCS、MeloongCore 和 PCLLF.MMCC.Core。版本识别、安装清单、内存策略、模组与资源规则、世界元数据、备份和依赖判断使用主线 C# 能力。Mac 的平台规则、下载、安装修复、Java 匹配、启动计划和账号协议也在 C# 层。
- Swift 通过应用包内的 `Core/WorkbenchCore` 执行单次操作。标准输入是 JSON 对象，标准输出逐行返回进度和最终结果。没有本地监听端口。刷新令牌保存在系统钥匙串，游戏访问令牌经管道传给 Java。
- Mac 侧当前面向支持 arm64 原生库的现代原版及稳定 Fabric。实例使用独立目录。已有 Java 版官方启动器根目录中的共享 `saves`、`mods` 不会自动移入实例。工作台不读取旧版 Mac 配置或 Windows 注册表。

## 目录与磁盘

| 用途 | 位置 |
| --- | --- |
| 工作台数据 | `~/Library/Application Support/PCL Living Fork Mac/` |
| 界面偏好与当前目录 | 工作台数据下的 `workbench-v1.json` |
| 默认游戏目录 | 工作台数据下的 `Minecraft/` |
| 下载的 Java | 工作台数据下的 `runtime/` |
| 实例、模组和存档 | 游戏目录下的 `versions/<实例名>/`、`mods/` 和 `saves/`，后两项位于对应实例内 |
| 公用依赖与资源 | 游戏目录下的 `libraries/` 和 `assets/` |
| 备份 | 游戏目录下的 `.workbench/<实例名>/world-backups/` |

工作台保留 Unicode 和大小写，使用 macOS 路径分隔符。Java 类路径使用冒号，所以游戏路径中不接受冒号。目录选择器解析用户选中的链接，核心仅规范化经核实的系统别名 `/var` 和 `/tmp`。游戏数据目录内的符号链接可能使相关操作被拒绝。Java 安装包内的已验证链接另行处理。

外置盘提供卷 UUID 时，工作台按卷和路径隔离实例偏好，并在请求前验证卷。核心在文件操作中复核目录的设备号和文件编号。安装与恢复在目标卷暂存，再独占移入目标。备份引擎按实例所在卷的大小写规则比较名称。磁盘断开时请先重连，在「游戏目录」重新扫描。不要在写入过程中强制拔盘。这里的存档备份与实例同盘，重要世界请另存一份到其他磁盘。

## 源码构建

部署目标为 macOS 13 或更高版本的 Apple Silicon 设备。开发需要能编译 SwiftUI 的完整 Xcode、.NET 10 SDK、Python 3。应用包包含自带的 .NET 运行时。使用 Git 克隆时先在仓库根目录执行 `git submodule update --init --recursive`。精简源码压缩包已含所需子模块文件。

```sh
cd macOS
./build.sh test
./build.sh release
open ../dist/macos/PCLLF.app
```

可以用 `BUILD_DIR` 指定输出目录。脚本优先尊重显式的 `DEVELOPER_DIR` 与 `SDKROOT`，系统选中命令行工具且装有完整 Xcode 时会在构建进程中选择 Xcode。产物为本机临时签名，未做 Developer ID 签名与公证。

未配置 Microsoft 公共客户端 ID 的构建仅开放试玩。开发者可在构建时设置已获授权且支持设备代码登录的 `PCLLF_CLIENT_ID`，也兼容主线的 `PCL_MS_CLIENT_ID`。仅传公开的应用 ID。不要写入客户端密钥、访问令牌或个人账号。

## 验证

- `./build.sh test` 运行账号协议、模拟安装与修复、启动参数及进程、实例管理、备份还原、导航和离屏渲染测试。页面图片输出到构建目录的 `Previews/`，实例和账号示例不写入真实配置。
- 将 `WORKBENCH_TEST_VOLUME` 指向已挂载的测试卷，安装和实例管理测试会在其新建的临时子目录中再执行一次。建议用大小写敏感的 APFS 卷覆盖默认卷以外的情况。
- 在仓库根目录运行 `dotnet run -c Release --project tests/PCLLF.Migration.Tests -- --defer-windows-links` 验证共享核心。Windows 文件链接测试由 Windows 环境使用 `--windows-links-only` 另行执行。
- 离线夹具不覆盖真实微软账号授权、完整游戏资源下载、进入游戏及实际服务器连接。当前未实现 Intel、Forge 或 NeoForge 安装、点对点组网和全部 Windows 功能。
