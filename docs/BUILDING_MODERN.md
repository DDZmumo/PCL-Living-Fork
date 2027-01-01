# 现代 C# 产品开发入口

主产品已在 `main` 上使用 C#、.NET 10 和 WPF。打开 [PCL-Living-Fork.sln](../PCL-Living-Fork.sln) 或 [PCL-Living-Fork.Modern.slnx](../PCL-Living-Fork.Modern.slnx)，将 [PCLLF.WpfHost](../src/WPF/Host/PCLLF.WpfHost.csproj) 设为启动项目。两个解决方案使用同一套产品代码。旧 VB 产品工程已退役，独立的历史测试 oracle 继续保留。

来源与许可见 [NOTICE.md](../NOTICE.md) 和 [SOURCE_PROVENANCE.md](../src/WPF/Modern/Main/SOURCE_PROVENANCE.md)。迁移期任务账本与审计报告保存在 Git 历史中，已不作为当前开发计划。

业务 Core 与 Windows/WPF 适配层已分为独立程序集，依赖方向、现存宿主约束和新 UI 接入要求见 [架构边界](ARCHITECTURE.md)。

当前默认工作台与经典对照的运行、内部壁纸材质和定向验证见 [WPF 工作台界面](GLASS_UI.md)。

## Windows 工具链与依赖

使用 Windows x64、.NET 10 SDK，以及支持 .NET 10/WPF 的 IDE。初始化固定 Shared 子模块：

```powershell
git submodule update --init MeloongCore
git -C MeloongCore rev-parse HEAD
```

Shared 固定为 `c774ae4c85fd94e0eaa171db21e78a65870df19b`，保留 `netstandard2.0`。普通精简包依赖已安装的 .NET 10 Desktop Runtime x64；在 Windows 上生成旧版兼容桥时继续使用 Visual Studio/Build Tools 的 .NET Framework 编译工具。在其他系统上，.NET 10 SDK 可使用 net48 参考程序集编译相同的兼容桥。

## 构建、启动和定向验收

构建与发布在同一工作树顺序执行，避免并发覆盖共享输出：

```powershell
dotnet restore PCL-Living-Fork.Modern.slnx
dotnet build PCL-Living-Fork.Modern.slnx --configuration Debug --no-restore -nr:false
```

日常开发可直接构建并启动 Windows 宿主。

```powershell
dotnet build src/WPF/Host/PCLLF.WpfHost.csproj --configuration Debug --no-restore -nr:false
dotnet run --project src/WPF/Host/PCLLF.WpfHost.csproj --configuration Debug --no-build
```

普通启动使用正常用户数据路径。需要隔离验证时，使用仓库现有测试宿主，不伪造 CI 守卫环境。可选 LegacyLink 编译模式使用 `-p:EnableLegacyLink=true`；编译通过与服务实际可用是不同的验证范围。

测试按受影响链选择，例如：

```powershell
dotnet run --project tests/PCLLF.Migration.Tests/PCLLF.Migration.Tests.csproj --configuration Debug --no-build -- --group world-backups
```

真实 WPF 组件与 Native facade 验收在 Windows 执行，入口分别见 [组件测试工程](../tests/PCLLF.Modern.Wpf.Tests/PCLLF.Modern.Wpf.Tests.csproj)和 [Native facade 说明](../tests/PCLLF.Native.Facade.Tests/README.md)。源码、组件测试、冷启动、真实账号和 Minecraft 启动结果分别报告。

只构建业务库时不需要 WPF 工具链：

```powershell
dotnet build src/Core/PCLLF.Core/PCLLF.Core.csproj --configuration Debug -nr:false
dotnet run --project tests/PCLLF.Migration.Tests/PCLLF.Migration.Tests.csproj --configuration Debug -- --group foundation
```

纯业务测试通过 `ProjectReference` 引用产品使用的 Core DLL，不再链接生产源码另编一份。`foundation` 组同时核对程序集边界、资源归属和 ZIP 流读取契约。Core 的框架目标为 `net10.0`；Windows 服务由单独的实现工程注入。物理目录校验、受管进程等功能按当前平台能力执行。

应用服务的状态归属和接入边界见 [架构说明](ARCHITECTURE.md#应用服务与状态归属)。定向验证使用 `foundation` 与 `validation-loaders` 业务组，以及 Windows Main 的 `application-services` 组；账号链另行选择 `account-ui`。本地 facade 运行前设置 `$env:PCL_NATIVE_REPOSITORY_ROOT = $PWD.Path`，不要伪造 CI 环境。

### 三种 Windows 构建

`ShellFlavor` 默认值为 `Both`。单端构建只选择可用的工厂，保留旧的注册表偏好。用不同目录发布，避免把另一个模式遗留的文件当成本次产物。非 Windows 主机可以使用同一 SDK 交叉编译。以下命令在仓库根目录执行。

```powershell
$dir = Join-Path $PWD ("artifacts/shells/" + [Guid]::NewGuid().ToString("N"))
foreach ($flavor in "ModernOnly","ClassicOnly","Both") {
    dotnet publish src/WPF/Host/PCLLF.WpfHost.csproj -c Release -r win-x64 --self-contained false -p:EnableWindowsTargeting=true -p:ShellFlavor=$flavor -m:1 -o "$dir/$flavor"
    if ($LASTEXITCODE -ne 0) { throw "Publish failed for $flavor" }
}
python scripts/Test-LocalCi.py --suite shells
```

直接发布使用当前文件。矩阵脚本则从 Git 的 `HEAD` 和固定子模块导出三个隔离副本，单端副本没有另一端的私有目录。脚本检查 MSBuild 实际输入、DLL 依赖、动态引用、pack 键、资源和发布目录。证据在 `artifacts/shell-matrix/run-*/`。Windows 上的 `--suite shells` 还会对每个发布目录运行两个 worker 的协议测试。单文件产物由 `Build-ModernRelease.ps1` 和 `Build-Release.ps1` 的 `-ShellFlavor` 参数选择，正式发布默认保留两个模块。

### 无窗口开发验证

`scan` 可以只读查询指定游戏根。安装、备份、还原和启动必须在 `init` 创建的独立开发工作区里进行。请勿把真实游戏目录用作验证工作区。Mac 和 Linux 可在终端运行下面的命令。CLI 使用 .NET 10，完整 JVM 样例还需要包含 `javac` 的 JDK。安装多套 JDK 时可以显式设置 `JAVA_HOME`。

```sh
dotnet build PCLLF.Headless -c Release -warnaserror
cli=PCLLF.Headless/bin/Release/net10.0/PCLLF.Headless.dll
work=$(mktemp -d)
work=$(cd "$work" && pwd -P)
dotnet "$cli" --help
dotnet "$cli" init --workspace "$work"
dotnet "$cli" scan --root "$work"
dotnet "$cli" account --offline TestPlayer
python3 scripts/Test-LocalCi.py --suite headless --suite portable --suite architecture
```

普通版本包必须含与目标同名的 JSON 和 JAR。`install-plan` 输出归档 SHA-256、覆盖范围和目标。已有版本会返回 `confirmation`。核对后把它连同 `--decision replace --confirmation <值>` 交给 `install`。工作区标记、目录身份、组件、配置或归档内容改变时，旧确认失效。原目录进入 `install-backups`。URL 来源要求 SHA-256，传输使用 HTTPS，本地测试允许回环 HTTP。

`plan` 不创建游戏进程。`launch` 等待真实子进程退出并报告就绪状态和退出码。`mmc-inspect` 可以离线校验受管实例，执行受管计划要求 Windows 和符合政策的 Java。CLI 不接管真实微软账号。设备挑战、轮询、重试和代次提交由模拟 HTTP 的产品引擎测试验证。每次命令输出一个 JSON 结果，成功写入 stdout，错误写入 stderr。退出码 1 表示执行失败，2 为用法问题，3 缺授权，4 需要决定，5 无平台能力，130 表示取消。Ctrl+C 请求取消。

## 地图和投影预览验收

常规构建直接嵌入仓库提供的三个运行组件。修改对应源码后，在仓库根目录按需重建。

| 组件 | 构建入口 | 工具链 |
| --- | --- | --- |
| 群系和结构预测 | [native/cubiomes_bridge/Build.ps1](../native/cubiomes_bridge/Build.ps1) | Zig 0.14.1，脚本校验上游归档和参数表 |
| 图形组件 | [native/world_d3d11/Build.ps1](../native/world_d3d11/Build.ps1) | Visual Studio C++ Build Tools、Windows SDK 和 fxc |
| 区块生成 | [modern/Java/WorldGenWorker/Build.ps1](../modern/Java/WorldGenWorker/Build.ps1) | JDK 17 或更高。更新本地客户端校验清单时运行同目录的 `Update-Catalog.ps1` |

运行 [PCLLF.WorldPreview.Tests](../tests/PCLLF.WorldPreview.Tests/PCLLF.WorldPreview.Tests.csproj) 测试区块格式、缓存、相机与着色。可追加本机存档目录进行只读验证。原生测试可分别指定 `--groups world-preview` 和 `--groups schematic-preview`。

可选的 `world-gpu` 组会比较硬件与 CPU 像素并测量离屏吞吐量。设置 `PCLLF_MAP_FORCE_CPU=1` 可在常规界面测试中强制软件路径。运行 `world-worker` 组需要把 `PCLLF_MAP_WORKER_ROOT` 指向已安装客户端的游戏根目录，`PCLLF_MAP_WORKER_VERSION` 指定 Java 版版本。可选的 `PCLLF_MAP_TEST_LOADER` 指定测试实例名，该组使用独立的空模组目录。

## Release 发布包

普通 Debug、Release 和精简构建默认显示 `dev_edition`。`ModBase.ReleaseBaselineVersion` 用于更新比较，开发构建不会被同基线或更旧发布覆盖；更新通道仍决定是否接收预发布版。只有显式传入 `-OfficialRelease`／`LFOfficialRelease=true` 才使用正式发布身份。

本地精简测试包：

```powershell
$releaseOutput = Join-Path $PWD ('artifacts/slim-test/' + [Guid]::NewGuid().ToString('N'))
pwsh -NoProfile -File scripts/Build-Release.ps1 -Slim -Configuration Release -OutputPath $releaseOutput
```

正式版或预发布版先更新源码中的发布基线和数字程序集版本，再构建：

```powershell
$releaseOutput = Join-Path $PWD ('artifacts/public-release/' + [Guid]::NewGuid().ToString('N'))
pwsh -NoProfile -File scripts/Build-Release.ps1 -Slim -OfficialRelease -Configuration Release -OutputPath $releaseOutput
```

精简包不含 .NET 运行时。公开 EXE 自动包含旧版更新兼容桥，ZIP 内包含可直接运行的精简原生主程序，二者使用相同的公开文件名；兼容桥内嵌负载与 ZIP 内程序必须逐字节一致。`SlimRelease.Artifacts.json` 记录实际版本、角色、文件名、大小、SHA256、兼容桥标记和原生负载摘要。附件必须符合 [公开发布约定](PUBLISHING.md)。

源码不包含实际 Client ID 或 API Key。本地通过 `PCL_MS_CLIENT_ID`、`PCL_CURSEFORGE_API_KEY` 提供构建输入；CI 仅在对应步骤映射这两个值，生成器使用独立临时目录并在结束后清理。凭据不得进入命令行、日志或提交。

不带 `-Slim` 的 Native 自包含包保留给内部 CI、诊断和旧桥资格验证。其 `NativeRelease.Artifacts.json` 中的 `native-exe`、`native-zip`、`legacy-bridge`、`checksums` 是内部角色，不能直接当作公开附件清单上传。构建脚本只生成文件，不发布 Release。

## 本地 CI 与主分支检查

常规回归在本地执行，入口为 `scripts/Test-LocalCi.py`。从仓库根目录运行，使用 Python 3.10+、.NET 10 SDK、PowerShell 7 与 Windows PowerShell 5.1。首次执行前初始化固定版本的子模块，并安装 YAML 校验依赖。已安装 PyYAML 的环境可以省去第二条命令。

```powershell
git submodule update --init MeloongCore
python -m pip install --target artifacts/local-ci/python PyYAML==6.0.2
python scripts/Test-LocalCi.py
```

macOS 临时目录不区分大小写时，keybindings 和实例列表样例会在系统临时目录生成专用的区分大小写 APFS 稀疏映像，单次挂载容量上限 8 GiB，仅按实际写入占用空间。运行结束用 `diskutil eject` 卸载后删除映像。已有区分大小写的临时目录可用时，指定该目录为 `TMPDIR` 即可直接使用。

在非 Windows 系统上也可用 PowerShell 7 运行 `--suite package`。此项验证自包含包、精简包、兼容桥和 ZIP 的文件内容及凭据，不启动窗口或执行替换。Apple 芯片上读取 x64 凭据模块需要可运行的 x64 .NET 10 运行时和 Rosetta。例如 `python3 scripts/Test-LocalCi.py --suite package --x64-dotnet /path/to/x64/dotnet`。SDK 编译与其余检查仍使用本机架构。

默认只运行快速检查。下面的命令可按需选择。常规提交前推荐 `review`，发布前推荐 `all`。

```powershell
python scripts/Test-LocalCi.py --suite review
python scripts/Test-LocalCi.py --suite all
python scripts/Test-LocalCi.py --group world-backups --group legacy-java
python scripts/Test-LocalCi.py --facade-group resource-updates --facade-group glass-shell
python scripts/Test-LocalCi.py --suite wpf --config both
python scripts/Test-LocalCi.py --suite headless --suite portable --suite architecture
python scripts/Test-LocalCi.py --suite shells
python scripts/Test-LocalCi.py --suite headless --facade-group instance-list-scan
```

| 选项 | 本地执行内容 |
| --- | --- |
| `quick` | 文档、许可证、工作流选路与失败状态、CNB 合成数据测试 |
| `tools` | 迁移选择器、文档检测器、MMC 离线审计、升级凭据与归档拒绝用例 |
| `migration` | 按宿主注册表运行全部迁移组，Java 进程交接组单独运行。Linux 也能执行本平台适用的迁移用例 |
| `headless` | 实例、离线账号、模拟传输、拒绝过期确认、恢复撤销、崩溃分析、受控 JVM 及 MMC 样例 |
| `portable` | Agent.Core 与无渲染世界和投影测试 |
| `architecture` | 编译图、PE 依赖、公开签名、PDB 校验、反例和真实 CLI 无同步上下文执行。与 native 或 facade 同跑时比对桌面产物 |
| `shells` | 从已提交快照隔离构建和核验三种发布目录。Windows 追加壁纸与本地皮肤子进程协议 |
| `wpf` | 严格编译 WPF 组件和交接宿主测试，在 Windows STA 运行。包含 20 轮往返、目标构造和调度异常、超时、退出与回退 |
| `native` | 严格编译依赖和构建工具。核验宿主、两端资源、无重启更新替换、MMC 导出和可选 LegacyLink |
| `facade` | 从真实 Main 测试宿主枚举本地分组，逐组启动隔离子进程，另含四个显式启动用例 |
| `history` | 固定历史源清单、CLR4 路径对照、VB 编译器定位和历史凭据回归 |
| `package` | 无密钥本机打包、凭据读取和更新桥身份校验，Release 另验证精简包 |
| `review` | quick、tools、migration、headless、portable、architecture、shells、wpf、native 和脚本列出的日常 facade 组及 4 个显式组 |
| `all` | 以上所有单项，默认覆盖 Release 和 Debug，使用完整本地宿主分组 |

多项 `--suite` 可组合。可用 `--dotnet` 指定 SDK 可执行文件，或设置 `DOTNET_ROOT`。宿主启动测试需要 Java 8、JDK 17 和 Java 21，优先读取 `PCLLF_MMC_TEST_JAVA8`、`PCLLF_MMC_TEST_JAVA17`、`PCLLF_MMC_TEST_JAVA21` 指向的 java.exe，然后查找对应的 `JAVA_HOME_<版本>_X64` 和标准安装目录。历史工具和打包另需 Visual Studio Build Tools 与 .NET Framework 4.8。测试宿主只使用合成账号和受控输入。

本地入口会在子进程环境中移除发布密钥。主程序测试输出在 `bin/local-ci`，各项日志在 `artifacts/local-ci/`。打包用临时目录，完成后不保留发布附件。失败返回非零退出码。没有 Windows 符号链接权限时，脚本会标记延后检查的范围，发布机再运行真实链接用例与 CLR4 对照。升级离线夹具此时使用目录联接验证重解析点拒绝逻辑。不要伪造 hosted 环境变量。

### GitHub Actions

主分支四个必需状态名称保持不变。Build 统一检查固定子模块与变更范围，再核对所有选中任务的结果。失败、取消或意外跳过都会阻止通过。

- 代码 PR 和合并队列在 Linux 执行业务检查，在 Windows 验证两套 WPF、单端冷启动和三种构建。纯文档改动校验本地链接，纯 CNB 工具改动只跑镜像合成测试。没有可靠差异时同时执行编译及 CNB 检查。
- 发布机使用 `--windows-links-only` 执行文件和目录符号链接用例，覆盖本机资料、个人选项、按键、实例资源和 MMC 私有文件，并执行 CLR4 路径对照。缺少这些测试所需的权限会让发布检查失败。
- 合入 main 后，已打标签的版本跳过重复编译和打包。未打标签的新版本在干净的 Windows 环境生成正式候选包、校验密钥与更新桥、冷启动、注册表迁移和独立机器上的旧版升级。制品和回执仍绑定同一次运行。此流程不会自动创建 GitHub Release。
- 在 main 手动运行 Build 可执行干净环境的发布验收及连续交互检查。其他分支手动运行时执行 Linux、Windows 回归和合成镜像检查。发布后的 CNB 同步与 README 日历更新保持独立。

旧版升级验证使用仓库中长期保存的 [固定历史归档](../tests/fixtures/legacy-upgrade/README.md)，继续核对原始 ZIP 与 EXE 的长度、SHA256 和包内结构，不依赖会过期的 Actions 附件，也不改用漂移的最新版本。历史 VB 测试的编译器依次通过显式 `-VbcPath`、`PATH`、`vswhere` 定位，支持不同 Visual Studio 版本及自定义安装路径；可运行 `scripts/tests/Test-VbCompilerDiscovery.ps1` 验证定位逻辑。

## 源码职责与发布体积

| 路径 | 职责 |
| --- | --- |
| `src/WPF/Host` | Windows EXE 入口、模块选择和退出清理 |
| `src/WPF/Shared/HostContracts` | 交接、窗口恢复和模块接口 |
| `src/WPF/Modern/Main`、`src/WPF/Classic/Main` | 相互独立的 WPF 窗口与本地资源 |
| `src/Shared/Desktop` | 两端可分别编译的通用 WPF 代码、静态资源和生成规则 |
| `src/Core/PCLLF.Core/PCLLF.Core.csproj` | 编译 `PCLCS` 中的业务源码，目标 `net10.0`，兼容程序集名 `PCLCS` |
| `src/WPF/Shared/ModernCore/PCLLF.WPF.Core.csproj` | 编译 `PCLLF.WPF.Core` 中的控制器、契约与服务，目标 `net10.0-windows`，程序集名 `PCLLF.WPF.Core` |
| `presentation` | WPF 控件、页面、对话框与窗口表现层 |
| `modern/BuildEvents` | 原 WithEvents 事件绑定的生成与校验 |
| `modern/BuildResources` | 必要数据/原生资源及 WPF pack 资源清单 |

托管依赖通过正常依赖图或单文件 bundle 提供，不在主程序集资源中重复嵌入。Native 资源保留 `Custom`、`ForgeInstaller`、`Help`、`libwebp64`、`Transformer` 五个必要数据/原生负载。框架依赖的单文件包保留完整资源和身份校验，不使用会破坏 WPF 的裁剪来缩小体积。

Core 的七个嵌入资源继续保存在 `PCLCS.dll`，大小写、反斜线资源名和读取行为保持一致。`PCLLF.WPF.Core.dll` 由项目引用自动进入构建及发布输出；维护按 DLL 加载的诊断工具时需要同时提供它。历史 `src/Core/PCLLF.Core/Source/PCLCS.csproj` 是旧 net48 工程，不属于当前产品 solution。

版本说明使用原生 WPF Markdown 视图。Markdig 和其他第三方组件的许可保留在关于页与仓库第三方目录。
