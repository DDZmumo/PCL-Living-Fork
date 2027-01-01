# PCL-LF 第二阶段实施方案 · 两套 WPF 前端独立构建与切换

[阶段 1](PHASE1-WPF-DECOUPLING.md) · [阶段 2](PHASE2-WPF-SHELL-ISOLATION.md) · [阶段 3](PHASE3-WINDOWS-AVALONIA.md) · [阶段 4](PHASE4-CROSS-PLATFORM-MODERN.md)

> Codex 任务：在第一阶段共享业务服务上，将现代界面和经典界面拆成互不引用的 WPF 模块，由独立 Windows 宿主管理启动、切换和退出。保持双界面现有功能、视觉和发行入口，暂不引入 Avalonia。

**本轮进度**见 [S1–S7 实施记录](docs/PHASE2-PROGRESS.md)、[依赖去向](docs/phase2/dependency-inventory.md) 与 [验证清单](docs/phase2/verification.json)。三种组合已在干净副本上交叉构建和发布。Windows 窗口、升级重启与交互验收仍待实跑。

## 1. 开工检查与边界

- 阅读适用的 AGENTS.md、第一阶段进度、docs/ARCHITECTURE.md 与 scripts/Test-LocalCi.py。以实施时最新 main 或已合入的第一阶段分支为准。本文源路径取自 [cddff05](https://github.com/DDZmumo/PCL-Living-Fork/tree/cddff058e6dbf3b2852ba7666757a4e388273b50)，路径移动后按符号追踪。
- 先验证两个界面使用同一任务、登录、实例、进程和配置服务。遇到业务仍归某个窗口所有，先补齐对应第一阶段测试和服务。不要用跨界面委托保留业务依赖。
- 保存原工作区改动，在独立分支逐个交付 S1–S7。每个提交保持能构建，记录 `docs/PHASE2-PROGRESS.md`，包含现存引用、处置、构建组合、测试、未验项和回退点。每一步都用真实临时实例或本地样例验证。
- Windows 保留双界面。此阶段不实现 Linux/macOS 桌面，不提前重做主题、导航或现代化经典视觉。允许共享 WPF 基础库和中立的功能视图，禁止前端直接或通过共享库反向加载对方。

## 2. 交接时的入口和拆分去向

[现代项目](src/WPF/Modern/Main/PCL-Living-Fork.Modern.csproj) 在交接时直接通过 classic、classicPresentation、classicWpf 别名引用三个经典工程。[经典项目](src/WPF/Classic/Main/PCLLF.Classic.csproj) 本身是 Library。仅删除 extern alias 会破坏当前页面、样式与切换流程。先按下表建立特征测试。

| 源码或符号 | 目标与验证 |
|---|---|
| [LauncherEntryPoint](src/WPF/Host/LauncherEntryPoint.cs) 的 Main | 移到中立 Windows 宿主。WallpaperReaderWorker 和 LocalSkinServiceProcess 命令在初始化 UI 前分流。保持原命令行参数、标准输入输出、退出码和打包入口 |
| ConfigureClassic、ClassicContentAction | 改为注册前端工厂、功能提供者和路由。未知路由返回明确结果。现代界面不再写 ClassicFrontend 的静态委托 |
| CreateAbout、CreateLinks、GlassAboutPage | 抽出共享内容模型与打开链接操作。差异仅是外观时共享中立 WPF 视图加模板；导航、滚动容器由各前端创建 |
| ConfigureWorld、CreateClassicWorld、ExploreClassicWorld | 统一存档选择、种子与实例身份参数。世界数据服务共享，预览容器由发起方拥有。打开失败不关闭旧视图，成功后关闭来源一次 |
| CreateSchematicPreview、ForceCpuPreview、WorldGameRoot | 公共预览服务读取同一配置快照。经典仍在窗内弹层显示，关闭后取消加载并释放图形资源 |
| LauncherMarkup.LoadFragment、LoadClassicMarkup、PrepareWebP | 内容获取与校验沿用第一阶段。共享受限 WPF 解析器，样式由页面注入。验证经典 ColorBrushCard、WebP、主题切换。禁止依赖现代资源程序集才能解析 |
| [ClassicAgentSession](src/WPF/Classic/Main/Application/ClassicAgentSession.cs) | 经典卡片、滚动、工作区桥接归经典适配层。Agent 会话与历史由共享服务拥有。切换不重复发送或丢失流式响应 |
| [ShellPreparation](src/WPF/Modern/Main/Application/ShellPreparation.cs) | PrepareSwitch、GetClassicResources、方法预热由目标模块提供。宿主只调用 PrepareAsync，不缓存对方页面或按类型反射对方 |
| [LauncherShellSession](src/WPF/Modern/Main/Application/LauncherShellSession.cs) | Start、AskStyleOnce、RequestSwitch、ShowReplacement、PlayHandoff 和退出处理归宿主。界面模块负责构造窗口、就绪信号和本地转场 |
| 经典 csproj 中 Link 到 modern 的源文件 | 逐个分类，业务回到第一阶段层，通用展示移入中立目录，专属展示归本模块。检查 XAML、pack URI、资源生成器和脚本中的隐式路径 |

## 3. 目标工程与契约

以下为逻辑角色，按现有工程复用，不要求机械新建所有项目。

| 角色 | 可以引用 | 不能引用 |
|---|---|---|
| Windows.WpfHost | 两个选装的入口、WPF 公共层、应用服务和 Windows 实现 | 具体页面类型、直接操作页面内部控件 |
| Shell.Contracts | 中立请求、路由标识、选择和恢复数据 | Window、Dispatcher、页面对象、对方程序集类型 |
| Wpf.Shared | WPF 专属生命周期接口、公共资源、预览及控件 | 任一前端工程和其私有资源包 |
| Modern.Wpf | 共享服务、契约、公共 WPF 和自己的资源 | Classic 的所有工程、源文件、生成物 |
| Classic.Wpf | 共享服务、契约、公共 WPF 和自己的资源 | Modern 的所有工程、源文件、生成物 |

中立契约传递 ShellKind、RouteId、实例标识、可选子页和滚动锚点；明确不传 Window、Page、控件、事件委托、账号令牌或不可序列化的历史栈。WPF 宿主内部可定义专用接口，示意如下。第三阶段的现代 Avalonia 前端沿用中立数据，自行实现宿主适配。Windows 经典界面继续使用现有 WPF 接口，两套 WPF 的隔离与切换回归继续保留。

```csharp
public interface IWpfShellFactory
{
    ShellKind Kind { get; }
    Task PrepareAsync(CancellationToken cancellationToken);
    IWpfShell Create(ShellContext context);
}

public interface IWpfShell : IAsyncDisposable
{
    Window Window { get; }
    ShellSnapshot Capture();
    Task RestoreAsync(ShellSnapshot snapshot, CancellationToken cancellationToken);
    Task Ready { get; }
}
```

ShellContext 只提供所需服务及宿主动作。应用服务由宿主创建与销毁。窗口只拥有页面、展示订阅、计时器和本地取消源。跨界面切换不 dispose 共享下载、登录、游戏或联机会话。

## 4. 分步实施

### S1 建立单界面依赖清单

```bash
git grep -nE 'extern alias|classic::|classicPresentation::|classicWpf::|ClassicFrontend|ClassicPageStyle|UsesClassic' -- modern classic
git grep -nE 'ProjectReference|Compile Include|Link>|Page Include|Resource Include|pack://|;component/' -- modern classic presentation PCLLF.WPF.Core
python scripts/Test-LocalCi.py --help
```

对每条记录标明编译、资源、反射、路由或运行时依赖。用 MSBuild 评估后的引用和构建日志核验条件项。保存首次启动、双向切换、预览、登录、下载、窗体退出的基准结果和代表性截图。

### S2 建立 Windows 宿主

先从既有入口转发到中立宿主，维持原可执行文件名、程序集资源身份、清单、单实例、日志、更新器和子进程协议。若拆分 EXE 与库，检查相对路径、资源 URI、系统关联、升级脚本和自动更新重启目标。保持单一 Application 和 UI 消息循环。旧别名临时集中在宿主装配处，记录删除节点。

### S3 两套窗口工厂和资源隔离

分别实现工厂，逐个迁移 Prepare、Create、Restore、Ready、Dispose。资源按窗口或前端资源字典查找，公共资源显式声明。不要向 Application 全局累计写入两套同名样式。校验浅深色、DPI、图标、字体和语言；单独加载某个前端时不解析另一套 pack URI。

### S4 移除跨前端功能注入

按“关于与链接 → 主页与图片 → Agent → 投影 → 世界探索”逐项替换 ConfigureClassic。每项先做独立测试再删旧委托。共享视图由公共层创建，无现代或经典页面子类依赖。差异大的页面保留两个精简视图，复用同一应用服务。处理保存、返回、取消、释放和打开失败，避免跨窗口复用已挂载的控件。

### S5 切换时保证单一会话

1. 用宿主级互斥防止重复切换，处理窗口关闭与应用退出。存在不可移交的文件选择或业务决定时，明确延后或取消切换，不能自动确认。
2. 捕获可恢复导航、窗口显示器与逻辑尺寸、选中实例和焦点。当前窗口保持可回退。准备目标资源，UI 创建和挂载在 WPF 线程执行。
3. 目标窗口先绑定同一服务的最新快照，再接续事件，按任务 ID 和版本去重。Ready 依赖实际挂载与就绪信号。等待不能阻塞 Dispatcher，也不得出现“先等 Loaded 后 Show”的死等。
4. 成功后移交 MainWindow、主输入与活动通知，再保存偏好，解除源窗口订阅、清理本地资源并关闭。避免最后一个窗体关闭提前终止进程。
5. 创建、恢复、超时或渲染失败时销毁目标，恢复源窗体、焦点和命令，保持原偏好。未知页面回到目标首页并保留业务选择。禁止重复启动、重复登录或重做安装。

### S6 完成物理隔离

删掉两个前端之间全部直接与传递引用、跨目录 Link、反射类型名和动态加载。共享内容先移出任一前端私有目录。对同名 PCL 类型通过公开工厂隐藏，不强制全仓库改命名空间。只有宿主组合项目选择引用哪些模块。单界面构建不注册缺失模块，不显示不可用切换入口。旧偏好指向缺失界面时回退到可用界面。

### S7 回归与交付

给构建脚本增加可重复的 ModernOnly、ClassicOnly 和 Both 三种配置或等价测试宿主，文档记录实际命令。每种组合用新的输出目录和干净工作区构建，验证实际发布目录、资源清单、程序集依赖和动态加载。单独构建时不要借用双界面构建留下的 DLL。不要删除用户工作区中的目录来模拟缺失模块。

## 5. 验收矩阵

| 场景 | 通过条件 |
|---|---|
| 只带现代 / 只带经典 | 两种分别冷启动，实例、账号、下载、设置、关于、主页、世界和投影可用，无另一套模块加载 |
| 双界面 | 首次选择、记忆偏好、双向切换、关闭与重启行为吻合基线 |
| 连续切换 | 建议至少 20 次往返。检查旧窗口弱引用、订阅计数、计时器、内存趋势和原生资源。预热缓存与泄漏分开记录 |
| 运行中切换 | 下载、登录、游戏、Agent 与联机继续；一次业务事件只产生一次主动提示；任务可继续取消 |
| 故障注入 | 目标资源缺失、构造异常、就绪超时、连续点击或退出均可回退或退出，无孤立窗口 |
| 安装与升级 | 原发布路径和更新重启正确，两个 worker 子命令未额外启动窗口，已有用户配置和账号可读 |

Windows 回归入口以仓库版本为准，现有基线如下。

```powershell
python scripts/Test-LocalCi.py --suite facade --facade-group classic-shell --facade-group glass-shell
python scripts/Test-LocalCi.py --suite wpf --suite native --suite facade
```

完成时提交三种构建证据、依赖检查、双向切换记录、功能差异和待迁移的 WPF 专属类型清单。若仍需要另一界面的产物才能启动，阶段未完成。回退以最近通过三种构建的提交为边界，保留第一阶段共享服务和用户数据。
