# 两套界面拆分前的依赖与处置

对应 [S1 与 S6](../../PHASE2-WPF-SHELL-ISOLATION.md)。下列行号固定在 `604b46d0`，用方案中的两条 `git grep` 命令加该版本即可复查。一个源行可能含多个 XML 项，表按命中行计数。当前路径以仓库根为起点。表中保留了类型重名等非依赖命中，避免把文本搜索次数当作程序集边数。

版本限定的图像地址由所属模块解析。原配置中的 `LivingPCL`、官方旧名和无程序集地址继续经过图标兼容入口。经典的 `SharedPayload` 反向反射加载已删除，每个模块均从自身程序集读取五个原始资源。`ModernOnly`、`ClassicOnly` 和 `Both` 的实际源文件、元数据、字符串及包键由 [矩阵检查](../../scripts/Test-ShellMatrix.py) 核对。

## 别名、路由和窗口调用（104 行）

| 原文件 | 原行号 | 类别 | 处置 |
|---|---|---|---|
| `src/WPF/Classic/Main/Application.xaml.cs` | 390 | 运行时准备 | [经典本地](../../src/WPF/Classic/Main/Application.xaml.cs) |
| `src/WPF/Classic/Main/ClassicAgent.cs` | 21 | 窗口生命周期 | [经典本地](../../src/WPF/Classic/Main/ClassicAgent.cs) |
| `src/WPF/Classic/Main/ClassicAgent.cs` | 64 | 路由与工厂 | [经典本地](../../src/WPF/Classic/Main/ClassicAgent.cs) |
| `src/WPF/Classic/Main/ClassicFrontend.cs` | 10 | 窗口生命周期 | [经典窗口适配器](../../src/WPF/Classic/Main/ClassicFrontend.cs) |
| `src/WPF/Classic/Main/ClassicTools.cs` | 126–127 | 窗口生命周期 | [经典本地](../../src/WPF/Classic/Main/ClassicTools.cs) |
| `src/WPF/Classic/Main/ClassicTools.cs` | 125 | 资源与主题 | [经典本地](../../src/WPF/Classic/Main/ClassicTools.cs) |
| `src/WPF/Classic/Main/ClassicTools.cs` | 116 | 路由与工厂 | [经典本地](../../src/WPF/Classic/Main/ClassicTools.cs) |
| `src/WPF/Classic/Main/ClassicTools.cs` | 124 | 运行时准备 | [经典本地](../../src/WPF/Classic/Main/ClassicTools.cs) |
| `src/WPF/Classic/Main/ClassicWorldPreview.cs` | 12 | 窗口生命周期 | [经典本地](../../src/WPF/Classic/Main/ClassicWorldPreview.cs) |
| `src/WPF/Classic/Main/ClassicWorldPreview.cs` | 74、93 | 路由与工厂 | [经典本地](../../src/WPF/Classic/Main/ClassicWorldPreview.cs) |
| `src/WPF/Classic/Main/Controls/ClassicOverlay.cs` | 147 | 路由与工厂 | [经典本地](../../src/WPF/Classic/Main/Controls/ClassicOverlay.cs) |
| `src/WPF/Classic/Main/Controls/MyMsg/MyMsgText.xaml.cs` | 25、35、38–39、41 | 路由与工厂 | [经典本地](../../src/WPF/Classic/Main/Controls/MyMsg/MyMsgText.xaml.cs) |
| `src/WPF/Classic/Main/Modules/ModMain.cs` | 209 | 窗口生命周期 | [经典本地](../../src/WPF/Classic/Main/Modules/ModMain.cs) |
| `src/WPF/Classic/Main/PCLLF.Classic.csproj` | 479 | 编译 | [核对编译项和项目图](../../src/WPF/Classic/Main/PCLLF.Classic.csproj) |
| `src/WPF/Classic/Main/Pages/PageLaunch/PageLaunchRight.xaml.cs` | 120–121、123 | 窗口生命周期 | [经典本地](../../src/WPF/Classic/Main/Pages/PageLaunch/PageLaunchRight.xaml.cs) |
| `src/WPF/Classic/Main/Pages/PageOther/AuxiliaryPageRuntime.cs` | 161–162 | 窗口生命周期 | [经典本地](../../src/WPF/Classic/Main/Pages/PageOther/AuxiliaryPageRuntime.cs) |
| `src/WPF/Classic/Main/Pages/PageOther/PageOtherAbout.xaml.cs` | 16 | 窗口生命周期 | [经典本地](../../src/WPF/Classic/Main/Pages/PageOther/PageOtherAbout.cs) |
| `src/WPF/Classic/Main/Pages/PageOther/PageOtherAbout.xaml.cs` | 40 | 路由与工厂 | [经典本地](../../src/WPF/Classic/Main/Pages/PageOther/PageOtherAbout.cs) |
| `src/WPF/Classic/Main/Pages/PageSetup/ClassicShellStyleCard.cs` | 61 | 资源与主题 | [经典本地](../../src/WPF/Classic/Main/Pages/PageSetup/ClassicShellStyleCard.cs) |
| `src/WPF/Classic/Main/Pages/PageSetup/PageSetupUI.xaml.cs` | 52、55 | 资源与主题 | [经典本地](../../src/WPF/Classic/Main/Pages/PageSetup/PageSetupUI.xaml.cs) |
| `src/WPF/Classic/Main/Pages/PageSetup/PageSetupUI.xaml.cs` | 118 | 运行时准备 | [经典本地](../../src/WPF/Classic/Main/Pages/PageSetup/PageSetupUI.xaml.cs) |
| `src/WPF/Classic/Main/Pages/PageSetup/SettingService.cs` | 33、54 | 资源与主题 | [经典本地](../../src/WPF/Classic/Main/Pages/PageSetup/SettingService.cs) |
| `src/WPF/Modern/Main/Application/Agent/ClassicAgentSession.cs` | 60、68、97、108、116、121 | 窗口生命周期 | [现代本地](../../src/WPF/Classic/Main/Application/ClassicAgentSession.cs) |
| `src/WPF/Modern/Main/Application/Agent/ClassicAgentSession.cs` | 3–6、13–14 | 编译 | [现代本地](../../src/WPF/Classic/Main/Application/ClassicAgentSession.cs) |
| `src/WPF/Modern/Main/Application/Agent/ClassicAgentSession.cs` | 35–36、55 | 资源与主题 | [现代本地](../../src/WPF/Classic/Main/Application/ClassicAgentSession.cs) |
| `src/WPF/Modern/Main/Application/Agent/ClassicAgentSession.cs` | 19、94、102 | 路由与工厂 | [现代本地](../../src/WPF/Classic/Main/Application/ClassicAgentSession.cs) |
| `src/WPF/Modern/Main/Application/Agent/ClassicAgentSession.cs` | 86 | 运行时准备 | [现代本地](../../src/WPF/Classic/Main/Application/ClassicAgentSession.cs) |
| `src/WPF/Modern/Main/Application/Agent/LauncherAgentRuntimeHost.cs` | 90 | 路由与工厂 | [模块各自编译](../../src/Shared/Desktop/Features/Agent/Application/LauncherAgentRuntimeHost.cs) |
| `src/WPF/Modern/Main/Application/LauncherEntryPoint.cs` | 19、31–32 | 窗口生命周期 | [组合宿主](../../src/WPF/Host/LauncherEntryPoint.cs) |
| `src/WPF/Modern/Main/Application/LauncherEntryPoint.cs` | 7–8、13 | 编译 | [组合宿主](../../src/WPF/Host/LauncherEntryPoint.cs) |
| `src/WPF/Modern/Main/Application/LauncherEntryPoint.cs` | 24–25、38、42、44 | 资源与主题 | [组合宿主](../../src/WPF/Host/LauncherEntryPoint.cs) |
| `src/WPF/Modern/Main/Application/LauncherEntryPoint.cs` | 26、34–35、40 | 路由与工厂 | [组合宿主](../../src/WPF/Host/LauncherEntryPoint.cs) |
| `src/WPF/Modern/Main/Application/LauncherEntryPoint.cs` | 22、27 | 运行时准备 | [组合宿主](../../src/WPF/Host/LauncherEntryPoint.cs) |
| `src/WPF/Modern/Main/Application/LauncherShellSession.cs` | 22、74、287 | 窗口生命周期 | [WpfShellHost 与本地入口](../../src/WPF/Shared/HostContracts/WpfShellHost.cs) |
| `src/WPF/Modern/Main/Application/LauncherShellSession.cs` | 2–3、8–9 | 编译 | [WpfShellHost 与本地入口](../../src/WPF/Shared/HostContracts/WpfShellHost.cs) |
| `src/WPF/Modern/Main/Application/LauncherShellSession.cs` | 284 | 路由与工厂 | [WpfShellHost 与本地入口](../../src/WPF/Shared/HostContracts/WpfShellHost.cs) |
| `src/WPF/Modern/Main/Application/ShellPreparation.cs` | 3–4、11–12 | 编译 | [各自工厂的 PrepareAsync](../../src/WPF/Modern/Main/Application/ShellPreparation.cs) |
| `src/WPF/Modern/Main/Application/WorldPreview/LauncherWorldBridge.cs` | 39 | 路由与工厂 | [模块各自编译](../../src/Shared/Desktop/Features/WorldPreview/LauncherWorldBridge.cs) |
| `src/WPF/Modern/Main/Glass/GlassAboutPage.cs` | 3–4 | 编译 | [现代本地](../../src/WPF/Modern/Main/Glass/GlassAboutPage.cs) |
| `src/WPF/Modern/Main/Glass/GlassAboutPage.cs` | 84 | 资源与主题 | [现代本地](../../src/WPF/Modern/Main/Glass/GlassAboutPage.cs) |
| `src/WPF/Modern/Main/Glass/GlassAgentSettingsPage.cs` | 177、411、435、554、595 | 资源与主题 | [模块各自编译](../../src/Shared/Desktop/Features/Agent/GlassAgentSettingsPage.cs) |
| `src/WPF/Modern/Main/Glass/GlassHomePage.cs` | 270 | 资源与主题 | [模块各自编译](../../src/Shared/Desktop/Features/Agent/GlassHomePage.cs) |
| `src/WPF/Modern/Main/Glass/GlassLinksPage.cs` | 168 | 资源与主题 | [现代本地](../../src/WPF/Modern/Main/Glass/GlassLinksPage.cs) |
| `src/WPF/Modern/Main/Glass/GlassPageResources.cs` | 256 | 运行时准备 | [模块各自编译](../../src/Shared/Desktop/Features/Controls/GlassPageResources.cs) |
| `src/WPF/Modern/Main/Glass/GlassSegmentBar.cs` | 26、45–46 | 资源与主题 | [模块各自编译](../../src/Shared/Desktop/Features/Controls/GlassSegmentBar.cs) |
| `src/WPF/Modern/Main/Glass/GlassWorldExplorerPage.cs` | 67、131、134 | 资源与主题 | [模块各自编译](../../src/Shared/Desktop/Features/WorldPreview/GlassWorldExplorerPage.cs) |
| `src/WPF/Modern/Main/Modules/Base/ModLoader.cs` | 584 | 窗口生命周期 | [共享任务登记与本地订阅](../../src/Shared/Desktop/Features/Tasks/Taskbar.cs) |
| `src/WPF/Modern/Main/Modules/Minecraft/LaunchDependencyCheck.cs` | 59、78–79 | 路由与工厂 | [模块各自编译](../../src/Shared/Desktop/Main/Modules/Minecraft/LaunchDependencyCheck.cs) |

## 编译、资源与同名命中（1599 行）

| 原文件 | 原行号 | 类别 | 处置 |
|---|---|---|---|
| `src/WPF/Shared/ModernCore/Downloads/DownloadInstallPageController.cs` | 156 | 资源定位 | [共用适配或构建](../../src/WPF/Shared/ModernCore/Downloads/DownloadInstallPageController.cs) |
| `src/WPF/Shared/ModernCore/Imaging/LegacyBitmap.cs` | 40、94、97、99 | 资源定位 | [共用适配或构建](../../src/WPF/Shared/ModernCore/Imaging/LegacyBitmap.cs) |
| `src/WPF/Shared/ModernCore/ModDependencies/ModStarMap.cs` | 216、264 | 类型名同词或生成规则 | [泛型 Link，保留](../../src/WPF/Shared/ModernCore/ModDependencies/ModStarMap.cs) |
| `src/WPF/Shared/ModernCore/PCLLF.WPF.Core.csproj` | 18 | 工程引用 | [核对编译项和项目图](../../src/WPF/Shared/ModernCore/PCLLF.WPF.Core.csproj) |
| `src/WPF/Shared/ClassicCore/Downloads/DownloadInstallPageController.cs` | 156 | 资源定位 | [经典本地](../../src/WPF/Shared/ClassicCore/Downloads/DownloadInstallPageController.cs) |
| `src/WPF/Shared/ClassicCore/PCLLF.Classic.WPF.Core.csproj` | 20 | 工程引用 | [核对编译项和项目图](../../src/WPF/Shared/ClassicCore/PCLLF.Classic.WPF.Core.csproj) |
| `src/WPF/Shared/ClassicCore/PCLLF.Classic.WPF.Core.csproj` | 50–58、60–63、65–66、68–69、71–72、74–75、77–78、80–81、83–84、86–87、89–90、92–93、95–96、98–99、101–103、105–107、109–110、112–113、115–116、118–119、121–122、124–125、127–128、130–132、134–135、137–138、140–142、144–145、147–148、150–151、153–154、156–157、159–160、162–164、166–167、169–170、172–173、175–176、178–179、181–182、184–185、187–188、190–191、193–194、196–197、199–200、202–203、205–206、208–209、211–213、215–216、218–219、221–222、224–227、229–234、236–240、242–244、246–251、253–254、256–257、259–260、262–263、265–268、270–271、273–274、276–277、279–280、282–283、285–286、288–289、291–292、294–295、297–304、306–307、309–310、312–313、315–316、318–319、321–322、326–333 | 编译或逻辑键 | [核对编译项和项目图](../../src/WPF/Shared/ClassicCore/PCLLF.Classic.WPF.Core.csproj) |
| `src/WPF/Classic/Main/Application/SkinLibraryApplicationService.cs` | 161 | 资源定位 | [模块各自编译](../../src/Shared/Desktop/Features/Skins/SkinLibraryApplicationService.cs) |
| `src/WPF/Classic/Main/ClassicMarkup.targets` | 9–12 | 资源与 BAML | [核对编译项和项目图](../../src/WPF/Classic/Main/ClassicMarkup.targets) |
| `src/WPF/Classic/Main/ClassicStartupSplash.cs` | 154 | 资源定位 | [经典本地](../../src/WPF/Classic/Main/ClassicStartupSplash.cs) |
| `src/WPF/Classic/Main/Controls/ClassicGlassBridge.cs` | 67 | 资源定位 | [经典本地](../../src/WPF/Classic/Main/Controls/ClassicGlassBridge.cs) |
| `src/WPF/Classic/Main/FormMain.xaml` | 9 | 资源定位 | [经典本地](../../src/WPF/Classic/Main/FormMain.xaml) |
| `src/WPF/Classic/Main/Glass/GlassLauncherView.xaml.cs` | 1206、1693、1698、2001 | 资源定位 | [经典本地](../../src/WPF/Classic/Main/Glass/GlassLauncherView.xaml.cs) |
| `src/WPF/Classic/Main/Glass/GlassPresentation.Update.cs` | 660 | 资源定位 | [经典本地](../../src/WPF/Classic/Main/Glass/GlassPresentation.Update.cs) |
| `src/WPF/Classic/Main/Glass/GlassPresentation.cs` | 31 | 资源定位 | [经典本地](../../src/WPF/Classic/Main/Glass/GlassPresentation.cs) |
| `src/WPF/Classic/Main/Glass/GlassShellRuntime.cs` | 453 | 资源定位 | [经典本地](../../src/WPF/Classic/Main/Glass/GlassShellRuntime.cs) |
| `src/WPF/Classic/Main/Modules/Minecraft/ModMinecraft.cs` | 255 | 资源定位 | [经典本地](../../src/WPF/Classic/Main/Modules/Minecraft/ModMinecraft.cs) |
| `src/WPF/Classic/Main/PCLLF.Classic.csproj` | 44–48 | 工程引用 | [核对编译项和项目图](../../src/WPF/Classic/Main/PCLLF.Classic.csproj) |
| `src/WPF/Classic/Main/PCLLF.Classic.csproj` | 20 | 类型名同词或生成规则 | [核对编译项和项目图](../../src/WPF/Classic/Main/PCLLF.Classic.csproj) |
| `src/WPF/Classic/Main/PCLLF.Classic.csproj` | 51–60、62–64、66–67、69–70、72–88、90–91、93–99、101–118、120–123、125–130、132–133、135–137、139–140、142–143、145、148、151、153–186、188–191、193–195、197–200、202–206、208–210、212–213、215–216、218–219、221–222、224–226、228–235、237–246、248–265、267–270、272–275、277–278、280–281、283–284、286–291、293–294、296–299、301–302、304–305、307–308、310–311、313–314、316–319、321–322、324–325、327–329、331–333、335–337、339–350、352–354、356–358、360–361、363–365、367–368、370–371、373–375、377–378、380–381、383–421、423–424、426–450、452–453、455–461、463–510、512–514、516–517、519–521、523–525、527–528、530–531、533–534、536–599、601、604、607、610、613、616、619、622、625、628、631、634、637、640、643、646、649、652、655、658、661、664、667、670、673、676、679、682、685、688、691、694、697、700、703、706、709、712、715、718、721、724、727、730、733、736、739、742、745、748、751、754、757、760、763、766、769、772、775、778、781、784、787、790、793、796、799、802、805、808、811、814、817、820、823、826、829、832、835、838、841、844、847、850、853、856、859、862、865、868、871、874、877、880、883、886、889、892、895、898、901、904、907、910、913、916、919、922、925、928、931、934、937、940、943、946、949、952、955、958、961、964、967、970、973、976、979、982、985、988、991、994、997、1000、1003、1006、1009、1012、1015、1018、1021、1024、1027、1030、1033、1036、1110、1117–1118、1120–1121、1123–1127、1129、1131–1132、1134–1137、1139 | 编译或逻辑键 | [核对编译项和项目图](../../src/WPF/Classic/Main/PCLLF.Classic.csproj) |
| `src/WPF/Classic/Main/PCLLF.Classic.csproj` | 144、147、150、462、600、603、606、609、612、615、618、621、624、627、630、633、636、639、642、645、648、651、654、657、660、663、666、669、672、675、678、681、684、687、690、693、696、699、702、705、708、711、714、717、720、723、726、729、732、735、738、741、744、747、750、753、756、759、762、765、768、771、774、777、780、783、786、789、792、795、798、801、804、807、810、813、816、819、822、825、828、831、834、837、840、843、846、849、852、855、858、861、864、867、870、873、876、879、882、885、888、891、894、897、900、903、906、909、912、915、918、921、924、927、930、933、936、939、942、945、948、951、954、957、960、963、966、969、972、975、978、981、984、987、990、993、996、999、1002、1005、1008、1011、1014、1017、1020、1023、1026、1029、1032、1035、1128 | 资源与 BAML | [核对编译项和项目图](../../src/WPF/Classic/Main/PCLLF.Classic.csproj) |
| `src/WPF/Classic/Main/Pages/PageDownload/PageDownloadInstall.xaml` | 117、125、130、147、155、160、177、185、190、207、215、220、239、247、252、269、277、282、299、307、312 | 资源定位 | [经典本地](../../src/WPF/Classic/Main/Pages/PageDownload/PageDownloadInstall.xaml) |
| `src/WPF/Classic/Main/Pages/PageDownload/Resource/MyResourceItem.xaml` | 31 | 资源定位 | [经典本地](../../src/WPF/Classic/Main/Pages/PageDownload/Resource/MyResourceItem.xaml) |
| `src/WPF/Classic/Main/Pages/PageInstance/MyLocalModItem.xaml` | 28 | 资源定位 | [经典本地](../../src/WPF/Classic/Main/Pages/PageInstance/MyLocalModItem.xaml) |
| `src/WPF/Classic/Main/Pages/PageInstance/PageInstanceOverall.xaml` | 31–42 | 资源定位 | [经典本地](../../src/WPF/Classic/Main/Pages/PageInstance/PageInstanceOverall.xaml) |
| `src/WPF/Classic/Main/Pages/PageLaunch/PageLaunchRight.xaml` | 45 | 资源定位 | [经典本地](../../src/WPF/Classic/Main/Pages/PageLaunch/PageLaunchRight.xaml) |
| `src/WPF/Classic/Main/Pages/PageOther/PageOtherAbout.xaml` | 26、31、36、41、99、104、109、114、119、124、129、134、139、144 | 资源定位 | [经典本地](../../src/WPF/Classic/Main/Pages/PageOther/PageOtherAbout.cs) |
| `src/WPF/Classic/Main/Pages/PageOther/PageOtherAbout.xaml.cs` | 100 | 资源定位 | [经典本地](../../src/WPF/Classic/Main/Pages/PageOther/PageOtherAbout.cs) |
| `src/WPF/Classic/Presentation/PCLLF.Classic.Presentation.csproj` | 23–24 | 工程引用 | [核对编译项和项目图](../../src/WPF/Classic/Presentation/PCLLF.Classic.Presentation.csproj) |
| `src/WPF/Classic/Presentation/PCLLF.Classic.Presentation.csproj` | 25–121、123–124、126–127、129–130、132–133、135–136、138–141、145–157 | 编译或逻辑键 | [核对编译项和项目图](../../src/WPF/Classic/Presentation/PCLLF.Classic.Presentation.csproj) |
| `src/WPF/Classic/Presentation/PCLLF.Classic.Presentation.csproj` | 142–144、158–170 | 资源与 BAML | [核对编译项和项目图](../../src/WPF/Classic/Presentation/PCLLF.Classic.Presentation.csproj) |
| `classic/presentation/Controls/CompiledControlLoader.cs` | 20、22 | 资源定位 | [经典本地](../../classic/presentation/Controls/CompiledControlLoader.cs) |
| `classic/presentation/Controls/MyImageView.cs` | 29 | 资源定位 | [经典本地](../../classic/presentation/Controls/MyImageView.cs) |
| `classic/presentation/Foundation/LegacyBaseXaml.cs` | 21 | 资源定位 | [模块各自编译](../../src/Shared/Desktop/Features/Markup/Presentation/LegacyBaseXaml.cs) |
| `modern/BuildEvents/LfWithEvents.targets` | 14 | 编译或逻辑键 | [核对编译项和项目图](../../modern/BuildEvents/LfWithEvents.targets) |
| `modern/BuildEvents/tests/ToolChecks/ToolChecks.csproj` | 5 | 编译或逻辑键 | [核对编译项和项目图](../../modern/BuildEvents/tests/ToolChecks/ToolChecks.csproj) |
| `modern/BuildResources/tests/ResourceChecks/ResourceChecks.csproj` | 10 | 编译或逻辑键 | [核对编译项和项目图](../../modern/BuildResources/tests/ResourceChecks/ResourceChecks.csproj) |
| `src/Core/PCLLF.Core/PCLLF.Core.csproj` | 41–42 | 工程引用 | [核对编译项和项目图](../../src/Core/PCLLF.Core/PCLLF.Core.csproj) |
| `src/Core/PCLLF.Core/PCLLF.Core.csproj` | 74 | 类型名同词或生成规则 | [核对编译项和项目图](../../src/Core/PCLLF.Core/PCLLF.Core.csproj) |
| `src/Core/PCLLF.Core/PCLLF.Core.csproj` | 27 | 编译或逻辑键 | [核对编译项和项目图](../../src/Core/PCLLF.Core/PCLLF.Core.csproj) |
| `src/WPF/Modern/Main/Application/AboutContent.cs` | 11、13–14、19–28 | 资源定位 | [Core 服务](../../src/Core/PCLLF.Core/Source/Application/AboutContent.cs) |
| `src/WPF/Modern/Main/Application/AboutLicenses.cs` | 22 | 资源定位 | [模块各自编译](../../src/Shared/Desktop/Features/About/AboutLicenses.cs) |
| `src/WPF/Modern/Main/Application/MinecraftLaunchLogWindow.cs` | 638 | 资源定位 | [模块各自编译](../../src/Shared/Desktop/Main/Application/MinecraftLaunchLogWindow.cs) |
| `src/WPF/Modern/Main/Application/ShellPreparation.cs` | 97 | 资源定位 | [各自工厂的 PrepareAsync](../../src/WPF/Modern/Main/Application/ShellPreparation.cs) |
| `src/WPF/Modern/Main/Application/ShellStyleChooser.cs` | 91 | 资源定位 | [现代本地](../../src/WPF/Modern/Main/Application/ShellStyleChooser.cs) |
| `src/WPF/Modern/Main/Application/SkinLibraryApplicationService.cs` | 147 | 资源定位 | [模块各自编译](../../src/Shared/Desktop/Features/Skins/SkinLibraryApplicationService.cs) |
| `src/WPF/Modern/Main/CredentialBuild.targets` | 7 | 编译或逻辑键 | [核对编译项和项目图](../../src/Shared/Desktop/Main/CredentialBuild.targets) |
| `src/WPF/Modern/Main/FormMain.xaml` | 8 | 资源定位 | [现代本地](../../src/WPF/Modern/Main/FormMain.xaml) |
| `src/WPF/Modern/Main/Glass/GlassAboutPage.cs` | 349 | 类型名同词或生成规则 | [现代本地](../../src/WPF/Modern/Main/Glass/GlassAboutPage.cs) |
| `src/WPF/Modern/Main/Glass/GlassCrashBanner.cs` | 102 | 资源定位 | [模块各自编译](../../src/Shared/Desktop/Main/Glass/GlassCrashBanner.cs) |
| `src/WPF/Modern/Main/Glass/GlassFavoriteBatchView.cs` | 100 | 资源定位 | [现代本地](../../src/WPF/Modern/Main/Glass/GlassFavoriteBatchView.cs) |
| `src/WPF/Modern/Main/Glass/GlassInstanceSelectionPage.cs` | 334 | 资源定位 | [现代本地](../../src/WPF/Modern/Main/Glass/GlassInstanceSelectionPage.cs) |
| `src/WPF/Modern/Main/Glass/GlassLauncherView.Ambient.cs` | 62 | 资源定位 | [现代本地](../../src/WPF/Modern/Main/Glass/GlassLauncherView.Ambient.cs) |
| `src/WPF/Modern/Main/Glass/GlassLauncherView.Home.cs` | 148 | 资源定位 | [现代本地](../../src/WPF/Modern/Main/Glass/GlassLauncherView.Home.cs) |
| `src/WPF/Modern/Main/Glass/GlassLauncherView.xaml.cs` | 271 | 资源定位 | [现代本地](../../src/WPF/Modern/Main/Glass/GlassLauncherView.xaml.cs) |
| `src/WPF/Modern/Main/Glass/GlassLinksPage.cs` | 194 | 资源定位 | [现代本地](../../src/WPF/Modern/Main/Glass/GlassLinksPage.cs) |
| `src/WPF/Modern/Main/Glass/GlassLivingPersonaAssets.cs` | 205 | 资源定位 | [模块各自编译](../../src/Shared/Desktop/Features/Agent/GlassLivingPersonaAssets.cs) |
| `src/WPF/Modern/Main/Glass/GlassPageResources.cs` | 37 | 资源定位 | [模块各自编译](../../src/Shared/Desktop/Features/Controls/GlassPageResources.cs) |
| `src/WPF/Modern/Main/Glass/GlassShellRuntime.cs` | 495 | 资源定位 | [现代本地](../../src/WPF/Modern/Main/Glass/GlassShellRuntime.cs) |
| `src/WPF/Modern/Main/Glass/LauncherEdition.cs` | 40 | 资源定位 | [模块各自编译](../../src/Shared/Desktop/Features/About/LauncherEdition.cs) |
| `src/WPF/Modern/Main/Glass/LauncherMarkupControls.cs` | 270 | 资源定位 | [模块各自编译](../../src/Shared/Desktop/Features/Markup/LauncherMarkupControls.cs) |
| `src/WPF/Modern/Main/Glass/Onboarding/GlassOnboardingPages.cs` | 91 | 资源定位 | [现代本地](../../src/WPF/Modern/Main/Glass/Onboarding/GlassOnboardingPages.cs) |
| `src/WPF/Modern/Main/MainResources.targets` | 14 | 类型名同词或生成规则 | [核对编译项和项目图](../../src/Shared/Desktop/Main/MainResources.targets) |
| `src/WPF/Modern/Main/MainResources.targets` | 13 | 编译或逻辑键 | [核对编译项和项目图](../../src/Shared/Desktop/Main/MainResources.targets) |
| `src/WPF/Modern/Main/Modules/Base/ModBase.cs` | 82 | 资源定位 | [模块各自编译](../../src/Shared/Desktop/Main/Modules/Base/ModBase.cs) |
| `src/WPF/Modern/Main/Modules/Minecraft/MinecraftLogoCompatibility.cs` | 26、28 | 资源定位 | [模块各自编译](../../src/Shared/Desktop/Main/Modules/Minecraft/MinecraftLogoCompatibility.cs) |
| `src/WPF/Modern/Main/PCL-Living-Fork.Modern.csproj` | 14–16、19–20 | 工程引用 | [核对编译项和项目图](../../src/WPF/Modern/Main/PCL-Living-Fork.Modern.csproj) |
| `src/WPF/Modern/Main/PCL-Living-Fork.Modern.csproj` | 22–26、31–182、285–308、319–325、327–331、341 | 编译或逻辑键 | [核对编译项和项目图](../../src/WPF/Modern/Main/PCL-Living-Fork.Modern.csproj) |
| `src/WPF/Modern/Main/PCL-Living-Fork.Modern.csproj` | 27–30、184–231、233–284、326 | 资源与 BAML | [核对编译项和项目图](../../src/WPF/Modern/Main/PCL-Living-Fork.Modern.csproj) |
| `src/WPF/Modern/Main/Pages/PageInstance/PageInstanceOverall.xaml` | 33–44 | 资源定位 | [现代本地](../../src/WPF/Modern/Main/Pages/PageInstance/PageInstanceOverall.xaml) |
| `src/WPF/Modern/Presentation/PCLLF.Presentation.Modern.csproj` | 23–24 | 工程引用 | [核对编译项和项目图](../../src/WPF/Modern/Presentation/PCLLF.Presentation.Modern.csproj) |
| `src/WPF/Modern/Presentation/PCLLF.Presentation.Modern.csproj` | 25、28、31–39 | 编译或逻辑键 | [核对编译项和项目图](../../src/WPF/Modern/Presentation/PCLLF.Presentation.Modern.csproj) |
| `src/WPF/Modern/Presentation/PCLLF.Presentation.Modern.csproj` | 40 | 资源与 BAML | [核对编译项和项目图](../../src/WPF/Modern/Presentation/PCLLF.Presentation.Modern.csproj) |
| `presentation/Foundation/LegacyBaseXaml.cs` | 26 | 资源定位 | [模块各自编译](../../src/Shared/Desktop/Features/Markup/Presentation/LegacyBaseXaml.cs) |
| `presentation/PCLLF.Presentation.csproj` | 23 | 工程引用 | [核对编译项和项目图](../../presentation/PCLLF.Presentation.csproj) |

## 共同输入的去向

在功能模块先行迁移之后，`21a768c1` 迁移了其余 203 个文件。下表按目录和用途汇总该提交。每个文件的原路径与目标路径可通过 `git diff --name-status -M 21a768c1^ 21a768c1` 查看。每项可随对应提交反向迁移，不改配置或游戏数据。

| 分类 | 数量 | 共享目录 |
|---|---:|---|
| 构建规则 | 2 | `src/Shared/Desktop/Main` |
| 游戏适配 | 31 | `src/Shared/Desktop/Main/Modules/Minecraft` |
| WPF 控件 | 9 | `src/Shared/Desktop/Main/Controls`、`src/Shared/Desktop/Main/Controls/Behaviors` |
| 图像与包资源 | 85 | `src/Shared/Desktop/Main/Images`、`src/Shared/Desktop/Main/Images/Blocks`、`src/Shared/Desktop/Main/Images/Branding`、`src/Shared/Desktop/Main/Images/Crash`、`src/Shared/Desktop/Main/Images/Heads`、`src/Shared/Desktop/Main/Images/Icons`、`src/Shared/Desktop/Main/Images/Links`、`src/Shared/Desktop/Main/Images/ReleaseTypes`、`src/Shared/Desktop/Main/Images/Skins`、`src/Shared/Desktop/Main/Images/Themes`、`src/Shared/Desktop/Main/Resources` |
| 素材来源 | 1 | `src/Shared/Desktop/Main/Images/Links` |
| 内容适配 | 7 | `src/Shared/Desktop/Main/Modules/Resource` |
| 桌面基础设施 | 9 | `src/Shared/Desktop/Main/Modules/Base` |
| 继承的 WPF 视图 | 6 | `src/Shared/Desktop/Presentation/NativeWpf`、`src/Shared/Desktop/Presentation/NativeWpf/Controls`、`src/Shared/Desktop/Presentation/NativeWpf/Extensions`、`src/Shared/Desktop/Presentation/NativeWpf/General`、`src/Shared/Desktop/Presentation/NativeWpf/Utils` |
| 应用适配 | 15 | `src/Shared/Desktop/Main/Application` |
| 项目兼容 | 5 | `src/Shared/Desktop/Main`、`src/Shared/Desktop/Main/Compatibility`、`src/Shared/Desktop/Main/My Project`、`src/Shared/Desktop/Main/My Project/MyExtensions` |
| 设置适配 | 2 | `src/Shared/Desktop/Main/Pages/PageSetup` |
| 第三方适配 | 1 | `src/Shared/Desktop/Main/Modules/ThirdParty` |
| 更新、主题与进程 | 8 | `src/Shared/Desktop/Main/Modules` |
| 窗口表现 | 22 | `src/Shared/Desktop/Main/Glass` |

同一提交补齐了经典端的 23 个链接图标。额外的 Java 共用适配在 `c04d9a96` 单独合并。业务状态由 [LauncherSession](../../src/Core/PCLLF.Core/Source/Application/LauncherSession.cs) 及各领域服务持有，编译共享视图本身不会共享静态状态。
