# 现代工作台控件对照

本文按历史提交 `da77cbfc` 中的 `Windows/modern/Main/Glass/GlassPresentationResources.xaml` 对照 [Mac 原生界面源码](PCLLF.SwiftUI.Core/)。仅讨论现代工作台，经典界面不在迁移范围。Mac 运行时不加载此 XAML。

字典中有 54 处 `Style` 声明，包括 48 个具名样式、2 个顶层隐式样式和 4 个模板内的文字样式。下面按使用场景列出对应控件，另列 1 个具名 `ControlTemplate` 和 5 个具名 `DataTemplate`。颜色、文字、圆角等资源由 SwiftUI 主题和具体控件组合实现。

- **已接入** 表示能从所列页面找到实现和调用点。尺寸、字体和过渡仍以 Mac 代码为准。
- **系统提供** 表示交互由 SwiftUI 或 AppKit 管理。
- **部分** 表示已有相近操作，表内说明仍有差异的部分。
- **缺少** 表示未找到对应的独立控件或入口。

## 文字、焦点和通用按钮

主要实现位于 [Design.swift](PCLLF.SwiftUI.Core/Design.swift)、[PresentationControls.swift](PCLLF.SwiftUI.Core/PresentationControls.swift) 和 [SettingsControls.swift](PCLLF.SwiftUI.Core/SettingsControls.swift)。

| Windows 样式 | Mac 类型与入口 | 现状 |
| --- | --- | --- |
| `GlassPresentationFocus` | `WorkbenchField`、`SettingsSlider`、`VisualProfileChooser`，设置和表单 | 部分。输入框描边、滑块焦点圈和键盘选项分别实现，其他控件使用系统焦点。 |
| `GlassPresentationTextStyle` | `WorkbenchStyle`、`SettingsRow`、`DownloadCaption`，设置行与下载行 | 已接入。字号和前景色由 `Text` 与页面环境提供，字体使用 macOS 系统字体。 |
| `GlassPresentationButton` | `Action`、`Feedback`，刷新、导入等按钮 | 已接入。支持悬停、按压缩放和禁用。 |
| `GlassPresentationAccentButton` | `Action(prominent: true)`，Java 下载、实例确认 | 已接入。填充色与文字随深浅主题切换。 |
| `GlassCommand` | `Action`，实例资源工具栏 | 已接入。文字可配图标。 |
| `GlassPrimaryCommand` | `Action(prominent: true)`，打开文件夹、全部更新 | 已接入。与强调按钮复用同一个组件。 |
| `GlassCautionCommand` | `Action` 的 `CommandTone.caution`，批量禁用 | 已接入。普通操作和警示操作按色调区分。 |
| `GlassDangerCommand` | `Action` 的 `CommandTone.danger`，实例删除、资源详情移到废纸篓 | 已接入。最终确认使用系统警告框与 `destructive` 操作。 |
| `GlassPresentationRowButton` | `HoverRow`、`Feedback`，服务器列表 | 已接入。行背景与行内按钮分别处理。 |
| `GlassPresentationIconButton` | `IconAction`、`LauncherGlyph`，搜索框、分页和资源行 | 已接入。支持辅助功能标签及帮助提示，部分图标来自 SF Symbols。 |
| `GlassChoiceTile` | `VisualProfileChooser`、`InstanceLoginView`，视觉预设和实例登录方式 | 已接入。选中描边和内容由各卡片提供。 |
| `GlassSegmentCommand` | `WorkbenchSegments`，地图来源、模组详情、投影预览 | 已接入。支持左右方向键，选中底板跟随选择移动。 |
| `GlassCircleCommand` | `AccountIcon`，账号页的皮肤库、切换账号 | 已接入。使用圆形命中区域、悬停底色与按压反馈。 |
| `GlassSubtleCircleCommand` | `AccountIcon`，账号设置的返回按钮 | 已接入。小尺寸、低对比底色与强调按钮共用圆形控件。 |
| `GlassPrimaryCircleCommand` | `AccountIcon`、`AccountPill`，添加验证服务器和授权 | 已接入。添加验证服务器、保存皮肤名称使用实心圆，文字操作使用胶囊按钮。 |

## 选择、筛选和资源列表

主要实现位于 [ResourceRows.swift](PCLLF.SwiftUI.Core/ResourceRows.swift)、[LocalContent.swift](PCLLF.SwiftUI.Core/LocalContent.swift)、[Downloads.swift](PCLLF.SwiftUI.Core/Downloads.swift) 和 [DownloadDetail.swift](PCLLF.SwiftUI.Core/DownloadDetail.swift)。

| Windows 样式 | Mac 类型与入口 | 现状 |
| --- | --- | --- |
| `GlassPresentationDockButton` | `ResourceDock`、`ManagedResources.selectionBar`、`StackPage`，本地资源多选 | 已接入。选择条在内容区底部居中，保留 18 点底距，并为行列表留出操作栏的实际高度与 6 点间距。宽度不足时先缩小按钮间距，再切换至单行图标。 |
| `GlassPresentationBandRow` | `DownloadBand`、`ProjectRow`，下载分类和项目列表 | 已接入。基础内容最小高度 40 点，上下各留 6 点，整行显示悬停反馈。 |
| `GlassPresentationListAction` | `DownloadBand`、`ResourceVersionRow`，选择可安装版本 | 已接入。提供版本行、安装前审阅、整合包候选版本、差异确认与回退入口。 |
| `GlassPresentationRowSelector` | `ResourceLine`、`RowSelection`，本地资源多选 | 已接入。行首可单选，支持 ⌘、⇧、范围拖动与全选。模组页五个主按钮等宽，首项负责打开目录。 |
| `GlassPresentationCheckBox` | `WorkbenchCheckBox`，安装确认、整合包可选文件、启动检查 | 已接入。用 `ToggleStyle` 保存绑定和辅助功能语义。 |
| `GlassPresentationSettingsCheckBox` | `HomePanel` 的 `WorkbenchCheckBox`、`SettingsPage` 的 `GlassSwitch` | 部分。启动卡片使用方形勾选框，设置页大部分布尔选项使用开关。 |
| `GlassVisibilityChoice` | [VisibilityChoices](PCLLF.SwiftUI.Core/VisibilityChoices.swift)，个性化中的页面与功能显隐 | 已接入。可逐项控制主导航与子页，支持全部显示。隐藏入口后仍可从应用菜单或其他页面进入。 |
| `GlassPresentationSwitch` | `GlassSwitch`，设置、同步、克隆和日志 | 已接入。支持点击、滑动提交、方向键、禁用以及减少动态效果。 |
| `GlassPresentationRadioButton` | `ResourceRadios`、`SettingsMemory`，版本、加载器、内存模式 | 已接入。采用互斥按钮和选中底色，长选项组可水平滚动。 |
| `GlassResourceFilter` | `ResourceFilter`，按键冲突筛选 | 已接入。显示图标、类别和项目数。 |
| `GlassLocalResourceFilter` | `ManagedResources.listHeader` 的 `ResourceFilter`，模组和资源包列表 | 已接入。小窗口将次要选项合并到菜单。 |
| `GlassPresentationRadioBox` | `InstanceLoginView`，实例登录方式 | 部分。实例登录卡片采用 `RadioChoice` 圆环单选，通用系统对话框仍使用 macOS 样式。 |
| `GlassPresentationPickerList` | `ComponentCard`、`OptiFineCard` 中的 `ScrollView` 与 `LazyVStack` | 部分。已做受限高度的滚动列表，嵌套滚轮优先级由 macOS 决定。 |
| `GlassInstallVersionListItem` | `DownloadBand`、`ResourceVersionRow`，组件选择和资源版本 | 已接入。下载行区分选择、悬停和键盘焦点，设置选中辅助功能状态。 |

## 输入、下拉和搜索

[WorkbenchMotion.swift](PCLLF.SwiftUI.Core/WorkbenchMotion.swift) 提供 `glassInput()`，由 `WorkbenchField` 实现。下拉菜单可见 [DownloadResources.swift](PCLLF.SwiftUI.Core/DownloadResources.swift) 和 [Design.swift](PCLLF.SwiftUI.Core/Design.swift)。

| Windows 样式 | Mac 类型与入口 | 现状 |
| --- | --- | --- |
| `GlassPresentationInputHost` | `TextField`、`SecureField`、`TextEditor` 内部编辑区域 | 系统提供。编辑器的插入点、文本滚动及输入法由系统管理。 |
| `GlassPresentationInput` | `WorkbenchField`，服务器和账号配置表单 | 已接入。统一焦点、悬停、禁用和边距。 |
| `GlassPresentationTextBox` | `ServerForm`、`InstallForm` 的 `TextField` | 已接入。使用 `glassInput()`，部分紧凑字段另行设置布局。 |
| `GlassPresentationPasswordBox` | `CurseForgeSettings` 的 `SecureField` | 已接入。用于输入 API Key。Microsoft 登录使用设备代码流程。 |
| `GlassAuthoredTextBox` | `HelpElementView` 的 `TextField`、`WorkbenchField`，本地帮助卡片 | 部分。支持提示、初始值、只读文本和临时输入，不加载脚本、事件或动态绑定。 |
| `GlassPresentationComboItem` | `SettingsEntryList`、`GlassChoice`、`DownloadChoice` 内的选项按钮 | 已接入。勾号标明当前值，长列表按需创建。 |
| `GlassInlineTextBox` | `SkinLibraryPage` 的 `TextField`，皮肤重命名 | 已接入。在皮肤或披风卡片内编辑名称，回车提交，Esc 取消，错误就地显示。 |
| `GlassPresentationSearchBox` | `SettingsSearch`、`DownloadSearch`、`LocalSearch`，Java、下载和实例资源 | 已接入。按场景提供清空、提交和刷新。 |
| `GlassPresentationComboBox` | `GlassChoice`、`SettingsEntryList`、`SettingsInstancePicker`、`DownloadChoice` | 已接入。弹出窗口内可按值或显示名搜索下载选项，资源版本可另行键入。 |

## 滑块、折叠和滚动

滑块见 [SettingsControls.swift](PCLLF.SwiftUI.Core/SettingsControls.swift)，折叠组见 [InstanceTiles.swift](PCLLF.SwiftUI.Core/InstanceTiles.swift)，滚动边缘见 [PresentationControls.swift](PCLLF.SwiftUI.Core/PresentationControls.swift)。

| Windows 样式 | Mac 类型与入口 | 现状 |
| --- | --- | --- |
| `GlassPresentationThumb` | `SettingsSlider` 的圆形滑块，个性化和内存分配 | 已接入。20 点外圈，悬停与拖动时分别缩放内点，拖动保留抓取偏移。 |
| `GlassPresentationTrackButton` | `SettingsSlider` 的轨道和拖动手势 | 部分。点击轨道直接定位，未单独实现按住轨道连续重复的按钮。 |
| `GlassPresentationSlider` | `SettingsSlider.Scale`，背景模糊、不透明度、游戏内存 | 已接入。步进、范围、键盘方向和辅助功能增减由滑块处理。 |
| `GlassPresentationHueSlider` | [VisualColorPicker](PCLLF.SwiftUI.Core/VisualColorPicker.swift)，个性化中的导航与控件颜色 | 已接入。可拖动色相条和饱和度、明度平面，支持十六进制色值、方向键微调、Shift 加大步幅及重置。增强对比度下使用默认颜色。 |
| `GlassInstanceCopies` | `GridContents`、`InstanceTile`，实例下的测试副本 | 已接入。可展开和收起测试副本。备份与整合包视图采用相同折叠动作及独立内容容器。 |
| `GlassPresentationExpander` | `DisclosureCard`、`DownloadGroup`、`InstanceGroup`，帮助、版本和实例分类 | 已接入。标题箭头、展开状态和动画由对应容器控制。 |
| `GlassAuthoredCardExpander` | `HelpElementView`，本地帮助卡片 | 部分。支持普通卡片、可折叠标题、初始折叠和动画开关。子项使用顺序布局，不支持图层重叠。 |
| `GlassJavaVendorExpander` | `JavaVendorGroup`、`JavaSettings`，设置中的 Java 管理 | 已接入本机 Java 的供应商分组与展开。供应商分组不能代表所有发行商提供的运行时都可下载。 |
| `GlassPresentationScrollBar` | `ScrollView`、`NSScrollView`，列表及日志 | 系统提供。滚动条的形状、显示时机和拖动交由 macOS。 |
| `GlassPresentationScrollViewer` | `WorkbenchScroll`、`ScrollFade`，`StackPage` 和实例列表 | 部分。使用系统滚动惯性，主列表另有边缘渐隐。水平工具栏和局部弹窗使用各自的滚动区域。 |

## 隐式样式与模板

六个没有键名的样式按声明位置区分。行号仅用于定位上述字典中的原始声明。

| Windows 声明 | Mac 入口与差异 |
| --- | --- |
| 第 832 行，隐式 `ScrollBar` | 系统提供。与具名滚动条共用平台行为。 |
| 第 926 行，隐式 `ListBoxItem` | 部分。`HoverRow`、`DownloadBand` 等按场景处理选中与悬停，没有全局隐式样式。 |
| 第 119 行，普通按钮中的 `TextBlock` | `Action` 下的 `Text` 继承按钮前景色。 |
| 第 202 行，批量操作栏中的 `TextBlock` | `SelectionDock` 使用 12.5 点文字和选中数量徽标。 |
| 第 579 行，组合框选项中的 `TextBlock` | `DownloadChoice` 与 `SettingsEntryList` 的选项使用 `Text` 和选中勾号。 |
| 第 614 行，组合框当前值中的 `TextBlock` | `GlassChoice` 和 `DownloadChoice` 将当前选择显示在触发按钮里。 |

| Windows 具名模板 | Mac 入口与差异 |
| --- | --- |
| `GlassPresentationPlainButtonTemplate` | `Button`、`Feedback` 与行容器组合成透明底的操作项。 |
| `GlassResourceSelectionCommand` | 资源与收藏共用 `SelectionDock` 和 `DockCommand`，数量徽标与操作之间插入分隔线，取消选择在末尾。 |
| `GlassResourceCommandLabel` | `Action` 使用单行 `Text`。 |
| `GlassResourceCommandIcon` | `IconAction` 使用 `LauncherGlyph`，部分操作使用 SF Symbols。 |
| `GlassSchematicBlockRow` | [SchematicContents](PCLLF.SwiftUI.Core/SchematicPreview.swift) 的材料页显示 24 点像素图标、名称、方块 ID 和计数，可复制 ID。启用材质时对缺少贴图的方块标红并提供原因提示。 |
| `GlassSchematicBlockPair` | 材料页使用 `LazyVGrid`，按可用宽度在双列与单列之间切换。 |

## 现代工作台与独立窗口

- 默认未设置壁纸。主窗口和游戏日志共用 [WorkbenchBackdrop](PCLLF.SwiftUI.Core/GlassArt.swift)。AppKit 的窗后磨砂由系统合成，关闭透明度时改用主题色。自选静图用 Core Image 按窗口坐标采样，视频由 AVFoundation 播放，日志窗口只取首帧。
- 右上角的主题、最小化和关闭按钮由 [AppKit 窗口组件](PCLLF.SwiftUI.Core/WindowChrome.swift) 执行。独立账号面板有卡片组、角色切换和外置账号选择。列宽不足时，游戏日志的附加开关改用带名称的紧凑按钮。
- [页面动作](PCLLF.SwiftUI.Core/WorkbenchMotion.swift) 对齐新版进入、退出及账号层的位移、透明度和缩放。设置页支持逐页初始化，实例侧栏根据页面提供刷新或启动选项初始化。侧栏滚动时会把直接跳转的目标显示在可见范围内。
- [地图与投影](PCLLF.SwiftUI.Core/VoxelViewport.swift) 用原生窗口、Metal 和 AppKit 事件处理拖动、缩放、平移、坐标拾取与自由飞行。普通存档、快速预测和经过授权的原版生成有不同标识。真实材质缺失时用示意色，几何和材料计数分别来自共享解析器。

## 本地帮助卡片

在「更多 → 帮助 → 本地帮助卡片」选择 UTF-8 的 XML 或 XAML 文件。Mac 使用 [HelpXML](PCLLF.SwiftUI.Core/AuthoredHelp.swift) 只读解析静态元素，最多 256 KB、256 个元素、12 层嵌套。以下示例可以作为单独的 XML 文件打开。

```xml
<StackPanel>
  <MyCard Title="示例说明" CanSwap="True" IsSwapped="False">
    <TextBlock>此卡片可折叠。</TextBlock>
    <MyTextBox HintText="可在此临时记录版本号"/>
    <MyHint Text="关闭卡片后将清空输入。"/>
    <CopyText Title="复制说明" Text="示例文本"/>
  </MyCard>
</StackPanel>
```

`LauncherMarkupCard` 和 `LauncherMarkupTextBox` 分别是 `MyCard` 与 `MyTextBox` 的别名。`StackPanel` 可横向或纵向排列，`Separator` 可分隔内容。只有点击复制按钮才将规定的静态文字写入剪贴板。输入内容不会写回文件。解析器拒绝未知元素或属性、事件、标记扩展、DTD、实体声明、注释和处理指令，不加载图片或网络内容。

## 主页和帮助目录

[目录与搜索](Core/HelpLibrary.cs) 使用主线的相似度排序，标题、简介、关键词权重分别为 1、0.5 和 1.5。内置指南按 Mac 操作改写，保留 Windows 正式版 35 项公开帮助的链接名称。用户条目可放在工作台数据目录的 Help 子目录中。支持同名 JSON 和 XAML、子目录与 .helpignore。目录发生变化时由系统文件事件触发刷新。

[主页与目录正文](Core/ContentPages.cs) 将允许的元素解析成数据树，每页至多 1 MiB、1,800 个元素、24 层嵌套。SwiftUI 渲染卡片、折叠、提示、按钮、输入和分隔线。跳转、刷新、信息、帮助、复制及当前游戏启动等操作均有明确映射。显示远程图片必须点击加载，只接受受限的公共 HTTPS 图片请求。动态绑定、脚本、任意文件启动和未映射事件不执行。这个入口与上面的单文件静态卡片预览分开处理。

## 验证边界

[PresentationChecks.swift](Tests/PresentationChecks.swift) 覆盖勾选框、分段选择、禁用反馈、滚动边缘和投影视图。[SettingsControlChecks.swift](Tests/SettingsControlChecks.swift) 覆盖开关、滑块、轨道点击和步进。[WorkspaceChecks.swift](Tests/WorkspaceChecks.swift) 检查窗口按钮命中及最小化、恢复和关闭。[AuthoredHelpChecks.swift](Tests/AuthoredHelpChecks.swift) 检查本地帮助元素、内容限制和拒绝案例。[SelectionDockChecks.swift](Tests/SelectionDockChecks.swift) 检查三种密度、混合锁定和点击区域。[ResourceExportChecks.swift](Tests/ResourceExportChecks.swift) 检查批量导出、重名和目录隔离。具体结果以本次构建日志为准。

上表核对的是控件声明和页面调用位置。它不统计整合包更新、用户自定义页面、联机服务等业务流程的完成度。尚未逐项验证 Windows 与 Mac 的像素差、所有键盘焦点路径、VoiceOver 朗读顺序、触控板惯性和混合显示器缩放效果。
