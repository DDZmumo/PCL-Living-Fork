# M1 登录与账号会话

依据 [阶段一方案](../../PHASE1-WPF-DECOUPLING.md) 和 [程序集边界](../ARCHITECTURE.md) 对照主线 `3ee790ff` 的账号实现。下列测试是回归入口，本清单未运行测试、访问用户存储或发起真实授权。

## 装配与状态

路径以仓库根目录为准。表中「现代」相对 [modern/Main](../../modern/Main)，「经典」相对 [classic/modern/Main](../../classic/modern/Main)，「两端」指各自目录下的同名文件。

- [现代工程](../../modern/Main/PCL-Living-Fork.Modern.csproj) 和 [经典工程](../../classic/modern/Main/PCLLF.Classic.csproj) 分别编译自己的 `Application/LauncherApplicationServices.cs`、`Modules/Base/ModLoader.cs` 和各自的 ModLaunch（[现代](../../desktop/Shared/Main/Modules/Minecraft/ModLaunch.cs)、[经典](https://github.com/DDZmumo/PCL-Living-Fork/blob/3ee790ff3d450f2a259200593214abf8a4e140b0/classic/modern/Main/Modules/Minecraft/ModLaunch.cs)）。经典通过 Link 编译现代的 [MicrosoftLoginDialog.cs](../../desktop/Shared/Main/Modules/Minecraft/MicrosoftLoginDialog.cs) 和 [LauncherInstanceLogin.cs](../../desktop/Shared/Main/Application/LauncherInstanceLogin.cs)，定义 `PCLLF_CLASSIC`。因此 `LivingPCL`、`PCLLF.Classic` 的同名 DTO、Loader、静态状态各自独立。
- 两端 `LauncherApplicationServices.CreateAccountService` 将 [AccountApplicationService](../../PCLCS/Application/AccountApplicationService.cs) 的泛型参数绑定到本端 `ModLaunch.McLoginData` 和四种 `LoaderTask<输入, McLoginResult>`，输入分别是 `McLoginData`、`McLoginMs`、`McLoginLegacy`、`McLoginServer`。静态 `AccountOwner.Runtime` 持有五个任务，`ModLaunch` 的主登录、微软、离线、Nide、Auth 属性转接到这些任务。`ModLaunch.CreateLaunchHost` 用 `LoginPort` 转接真实 Loader 的状态、输出、取消令牌，并直接绑定本端登录校验、输入和页面刷新回调。`ReadAccount` 从设置和当前外置角色推导显示状态，优先观察活跃主任务，否则观察当前方式的任务。公开快照只供显示，内部 `Settings.AccountSnapshot` 含敏感字段，不能公开或序列化到诊断。
- `Validate/SignIn/RequestCancellation/SignOut` 调用 `VerifyUiAccess → ModBase.RunInUi()`，`ReadSnapshot` 不做该检查。`SignIn` 先排除活跃启动和账号任务（含尚未收尾的工作线程），再经 `ModLaunch.McLoginAble(input)` 校验并强制启动主 Loader。现代还排除外置角色切换。返回 true 只表示已启动。M5 应保留业务互斥，把 UI 线程断言移到两端适配器。

## 调用路径

测试组名见下节。目标列为迁移建议。

| 真实入口 | 状态所有者 | 读取与副作用 | 旧 UI 回调 | 目标服务 | 现有测试与缺口 |
|---|---|---|---|---|---|
| 现代 [AddMicrosoft / UseMicrosoft](../../modern/Main/Glass/GlassAccountWorkspace.cs) → [SignInMicrosoftAsync](../../modern/Main/Application/LauncherAccountSession.cs) | 记录选择请求，直启微软 Loader | 新账号用空输入，已保存账号读取刷新输入。非实例选择且已登录时先退出，再强制登录 | 等待原任务，成功刷新皮肤。Dispatcher 复核页面和请求后完成选择，异常走 `Report` | 账号服务区分新增、切换、显式退出。替换成功前保留旧会话 | `account-ui`、`glass-account-ui`。补已有会话常规切号失败与取消 |
| 经典 [账号面板](../../classic/modern/Main/Accounts/ClassicAccountPanel.cs) 或 [MicrosoftView](../../classic/modern/Main/Accounts/ClassicAccountsPage.cs) → [ViaLoginPage](../../classic/modern/Main/Accounts/ClassicAccountOps.cs) → [StartLogin](../../classic/modern/Main/Pages/PageLaunch/PageLoginMs.xaml.cs) | [LoginClick](../../classic/presentation/Accounts/LegacyLoginPages.cs) 经 [LoginPageRuntime](../../classic/modern/Main/Pages/PageLaunch/LoginPageRuntime.cs) 直启微软 Loader | 常规切换可能先点 `BtnExit`，实例选择器保留原会话。工作线程用 `RunInUiWait` 取下拉框选择 | `BeginInvoke` 等换页，禁用控件并轮询进度，成功刷新启动页，失败走 `MicrosoftLoginFailed`，最后恢复按钮 | UI 只传账号引用，复用同一登录命令，移除控件持有的凭据 | `instance-login` 检查经典选择器。补经典六步成功、拒绝、迟到结果 |
| 普通与 MMC 启动、导出脚本 [RunLaunch / PrecheckLaunch](../../PCLCS/Launch/LegacyLaunchLifecycle.cs) | 共用主 Loader，[McLoginStart](../../PCLCS/Launch/LegacyLaunchAuthentication.cs) 分派并等待提供方 | 预检 `DispatchWait` 取输入，[StartGetInput](../../PCLCS/Loaders/LegacyLoaderTaskEngine.cs) 还可能再读。Nide 保留类型但拒绝登录 | 两端 `ModLaunch.cs` 提供 `ReadLoginInput/ValidateLoginData`。现代读会话，经典读登录页。成功分别调 `FormMain.RefreshLaunchAccount`、`FrmLaunchLeft.RefreshPage` | 启动服务固定目标和账号引用，账号服务用同一份输入预检和执行 | `application-services`、`mmc-authentication`。补预检后换实例、换账号及无 Dispatcher 启动 |
| [McLoginMsStart](../../PCLCS/Launch/LegacyLaunchAuthentication.cs) → [MsLoginStep1Refresh / MsLoginStep1New](../../PCLCS/Launch/LegacyLaunchOAuth.cs) | 微软 Loader 的输入、强制标记、线程身份和取消令牌 | 非强制且同名未过期可复用缓存。联网成功先保存再发布输出。缓存命中也设置 `HintBuy` | 安全限制、注册、购买、建档等仍调用 `MyMsgBox/OpenWebsite` | 复用现有协议，返回需要用户决定的原因与操作 | `foundation`、`account-ui`。补缓存临界过期、旧刷新与新切换竞争 |
| `ModLaunch.CreateDevicePrompt` → 现代 [GlassMessageDialog](../../modern/Main/Glass/GlassMessageDialog.cs) 或经典 [MyMsgLogin](../../classic/modern/Main/Pages/PageLaunch/MyMsgLogin.xaml.cs) | `WaitingMyMsgBox` 中的转换器和 [现代](../../presentation/Accounts/LegacyDeviceLoginDialog.cs)、[经典](../../classic/presentation/Accounts/LegacyDeviceLoginDialog.cs) 设备弹窗 | 引擎每 100 ms 读弹窗结果，弹窗工作线程打开网页、复制用户码、调用 `PollDevice`。取消只关闭所属请求，排队中标记退出，完成用原子交换去重 | `Button3Action/CancelClick`、动画、提示。网页授权后仍需验证游戏账号 | 账号服务负责轮询和截止时间。UI 仅接收限时挑战，无交互能力时返回需要输入 | `LoginNetworkViewChecks`、`foundation`。补队列耗尽有效期和取消后迟到成功 |
| 现代 [引导页](../../modern/Main/Glass/Onboarding/GlassOnboardingPages.cs) → [SignInMicrosoftAsync](../../modern/Main/Application/Onboarding/OnboardingBackend.SignIn.cs) | `OnboardingSignInGate`、临时引擎，独立于常规 Loader | [AuthenticateOnboardingMicrosoft](../../modern/Main/Application/Onboarding/OnboardingBackend.SignIn.Microsoft.cs) 复用六步并暂存结果。复查忙碌和实例限制后，保存会话、切换方式、写提示分步执行 | Dispatcher 显示验证码、复制和打开按钮，失败返回摘要 | 接入同一账号请求与提交路径，保留引导内嵌显示 | `instance-login` 覆盖方式限制。补引导全流程与并发切号 |
| 现代 [Agent](../../desktop/Shared/Features/Agent/Application/LauncherAgentAccountBridge.cs) 的 `SelectMicrosoftAsync / StartMicrosoftSignInAsync` | `InstanceLogin.AgentSwitch` 绑定实例选择代次和取消 | 已存账号直启微软 Loader，保留原会话，交互重授权校验原用户名。新授权给 `Accounts.SignIn` 传空输入，按当前 `ValidateMicrosoft` 会被拒绝 | `InvokeUiAsync` 复核输入、输出和已保存身份再切换 | 分开发起授权和校验可启动账号，保留本地授权边界 | `account-ui` 含 Agent 切换、错误账号和取消。补新授权入口 |
| [实例选择器](../../desktop/Shared/Main/Application/PageInstanceLogin.cs) 的 `AccountChoice.Cancel`、`Accounts.SignOut` | `InstanceLogin.Picking`、[AccountSessionActions](../../PCLCS/Application/AccountSessionActions.cs) | 撤销预选后微软任务通过弱引用复查归属。退出微软先取消再清 V2，保留迁移标记和历史。退出 Auth 取消、停用并清输入 | 现代 `ApplyExternalSelection`，经典 `FrmLaunchLeft.RefreshPage` | 按请求代次取消，等待实际线程收尾，提交前复查归属和取消 | `foundation`、`glass-account-ui`、`instance-login`。补重复取消、方式变化、旧线程迟到 |
| 现代 `LauncherAccountSession.SelectOffline`、经典 `ClassicAccountOps.UseOffline` → `McLoginLegacyStart` | 离线历史与 `OfflinePlayerUuid` | 选择和启动均可将名字去重置顶，按名取自定义或默认 UUID。启动校验空名、引号和 1.20.3 起的长度限制，两端新增表单限 16 字符 | 现代刷新皮肤，经典同步 `ComboName`、启动页与皮肤 | 复用 [OfflineLoginPolicy](../../PCLCS/Application/OfflineLoginPolicy.cs)，传入目标版本 | `foundation`、`instance-login`。补双端与无窗口对照 |
| 现代 [ShowSiteForm / UseCharacterAsync](../../modern/Main/Glass/GlassAccountWorkspace.cs) 或经典 `ExternalView` → 两端 `Glass/GlassSkinSites.cs` | `StoreGate`、角色选择归属、`InstanceLogin.SiteChoice`。现代另有 `ExternalCharacterSwitch` | `SignIn` 遵守记住密码选择。`UseCharacter` 或启动的 `LoginForLaunch` 验证、刷新或按已存凭据重登。`CommitCharacter` 重读站点、角色和旧会话再保存 | 现代经 Dispatcher 复核请求，经典核对选择器和当前方式。选角未完成阻止启动 | 统一 HTTPS 站点校验、角色提交和启动互斥，头像留给宿主 | `skin-site-authentication` 和 `account-ui` 中的 `AccountRoleSwitchChecks`。补并发刷新、角色撤销和落盘失败 |

两端 `CreateAccountService` 的 `Cancel` 委托将 `Accounts.RequestCancellation` 绑定为取消主任务和调用时当前方式的任务。未找到生产页面直接调用该命令。取消启动走 `Launch.RequestCancellation`，取消设备授权走弹窗，经典 [PageLoginAuthSkin.ExitLogin](../../classic/modern/Main/Pages/PageLaunch/PageLoginAuthSkin.xaml.cs) 在退出外置账号前还会取消主登录任务。迁移时须按请求关联到实际 Loader，区分取消请求和 [IsSettled](../../PCLCS/Application/ApplicationSnapshots.cs)。

## 不能丢失的 #260 行为

1. [LegacyLaunchOAuth](../../PCLCS/Launch/LegacyLaunchOAuth.cs) 依次执行刷新或设备授权、Xbox、XSTS、游戏令牌、所有权、玩家档案。没有刷新输入时发起设备授权，有输入时仅在明确失效或需要交互时转入设备授权。连接被拒绝不能证明账号失效。主登录任务经 `ModLaunch.SendLaunchRequest → ModNet.SendMicrosoftLogin` 调用 [LegacyNetworkRuntime.SendMicrosoftLogin](../../PCLCS/Network/LegacyNetworkRuntime.cs) 单次发包，限定端点、禁用 Cookie 和自动重定向，避开下载缓存、并行竞速和通用重试。
2. [MicrosoftLoginNetwork.Execute](../../PCLCS/Network/MicrosoftLoginNetwork.cs) 只重试当前阶段，最多三次尝试，每次上限 10 秒，阶段预算 24 秒。瞬时连接、DNS、超时、中断、服务错误等退避重试。429 要求正的 `Retry-After`，等待超过 5 秒或超预算即停止。区分主动取消和超时，代理、TLS、账号拒绝和异常响应不得盲重试。
3. [MicrosoftDeviceAuthorization.cs](../../PCLCS/Network/MicrosoftDeviceAuthorization.cs) 的 `ValidateDeviceChallenge` 先校验必填字段、期限和 HTTPS 地址白名单。`PollDevice` 独立计时，按服务器间隔等待，缺省 5 秒。等待授权不计失败，`slow_down` 持续加 5 秒，瞬时故障间隔翻倍，连续三次失败停止。拒绝、过期、重新授权与取消分开处理。当前有效期从开始轮询计算，迁移时要覆盖排队耗时。
4. `MicrosoftLoginFailure` 只传阶段、目标主机、错误分类、尝试次数、可选状态和建议。两端账号页的 `MicrosoftLoginDialog.Open` 可主动检查，`Report` 忽略取消并显示失败，启动走 `ShowMicrosoftLoginFailure`，任务列表用 `Summary`。现代 [GlassLoginDiagnostics.cs](../../modern/Main/Glass/GlassLoginDiagnostics.cs) 与经典滚动对话框保留各自样式。[DiagnoseAsync](../../PCLCS/Network/MicrosoftLoginDiagnostics.cs) 单独对五个根地址做无凭据 HEAD，每站 5 秒，响应只表示连通性。卸载取消检测，复制报告不带账号、代理地址、授权码、令牌、响应正文或堆栈。

## 存储与提交边界

- 两端 `Pages/PageSetup/Settings.cs` 注入各自的 `SharedAccountSync`，`Settings.Accounts.cs` 转发至 [LegacySettingsAccounts.cs](../../PCLCS/Settings/LegacySettingsAccounts.cs)。`SaveMicrosoftSession` 在锁内检查取消，合并更名前后历史、V2 会话和迁移标记，经 `WriteAccountValues → WriteAccountBatch → ApplyAccountMigration` 提交一次。保留字段加密、写后回读、异常恢复原值与类型、成功清缓存。锁只覆盖本端存储操作，跨宿主仍需共享会话和提交前代次检查。
- [RegistryValueName](../../PCLCS/Settings/LegacySettingsEngine.cs) 和 [LfRegistryStorage.OwnedNames](../../PCLCS/Settings/LfRegistryStorage.cs) 将微软键和 `LoginType_LF` 路由至 LF 专用节点。[账号存储说明](../microsoft-account-storage.md) 中登录类型共享的描述与源码有差异。实例 `AccountChoice.Accept` 单独复核实例、配置版本和原值，保存 `VersionLoginMethod`，只含方式及可选站点标识。外置站点列表、全局选择与启用状态也有独立写入，不能视作一个微软事务。
- 其他写入方包括两端 `Application/SkinLibraryApplicationService.cs` 的 `PublishMicrosoftProfile`，经 `SaveAccountGroup` 复核档案和原会话后更新资料。经典 [LegacyLoggedInPage.EditSkin/RefreshCape](../../classic/presentation/Accounts/LegacyLoggedInPages.cs) 和 [LegacySkinControl](../../classic/presentation/Accounts/LegacySkinControl.cs) 仍可触发微软任务。迁移需覆盖这些刷新入口，避免旧请求覆盖新会话。

## 回归入口与证据边界

- [Migration.Tests](../../tests/PCLLF.Migration.Tests) 的 `foundation` 通过 `ApplicationServiceTests` 纳入 `MicrosoftLoginNetworkTests`，`settings` 包含 `SettingsMicrosoftIsolationTests`。关注脱敏、退出顺序、重试边界和事务回滚。
- [Native.Facade.Tests](../../tests/PCLLF.Native.Facade.Tests) 的 `account-ui`、`glass-account-ui` 要分别在独立隔离进程运行。两者均调用 `AccountUiChecks.RunGlass`，后者启用实例固定方式。`LoginNetworkViewChecks` 含两版诊断与设备取消，`InstanceLoginChecks` 覆盖经典选择器。`credential-persistence` 检查凭据写入失败和脱敏。以上入口不能替代两版完整授权验收。
- M5 用模拟 HTTP、隔离存储、可控时钟和无同步上下文宿主补齐表内缺口。按请求核对最终提交次数、失败或取消后旧会话仍可用、迟到结果无写入。真实授权另列人工验收，日志和测试快照均不得记录凭据或设备码。
