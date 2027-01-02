# ModernOnly 自定义主页

在「设置 → 个性化」选择留空、内置提示、联网主页或本机 `.xaml`。先看预览，确认后再应用。预览不运行事件。按 F5 重新读取当前文件。读取失败时可以修正提示所指行后重试，或切回留空。本地模式只保存所选路径和模式，不改写源文件，不自动采用相邻的 `Custom.xaml`。

联网主页需要手动输入 HTTPS 直达地址并点击「联网预览」。拒绝 HTTP、重定向、凭据、IP、非标准端口、查询参数和片段。下载和解析成功后，仍需点击「应用主页」。[联网读取](../Backend/Home/OnlineHome.cs)按地址和内容摘要在预览数据目录保存独立快照。启动、F5 和主页刷新操作只重新校验已确认的快照。联网预览失败、取消或更换地址不会改变当前主页。如快照缺失或被修改，请重新联网预览。

[解析器](../Backend/Home/CustomHomeDocument.cs)把 WPF 片段转换成中立数据，[渲染器](../Modern/Views/Home/HomePages.Render.cs)按白名单构造控件。不加载 CLR 类型、代码、脚本、程序集、任意资源字典或绑定。输入框内容、选项、滑块和折叠状态仅在本次页面生效。

| 分组 | 支持范围 |
|---|---|
| 布局 | `StackPanel`、`WrapPanel`、`Grid` 及行列定义、`DockPanel`、`UniformGrid`、`Border`、`ScrollViewer`、`Expander`、`Separator`、`local:MyCard` |
| 内容 | `TextBlock`、`Label`、`Image`、`Path`、`local:MyImage`、`local:MyHint`、`local:MyLoading`。`TextBlock.Inlines`、`Run`、`Bold`、`Italic`、`Span`、`Underline`、`LineBreak` 转成纯文本和换行 |
| 交互 | `Button`、`CheckBox`、`RadioButton`、`TextBox`、`ComboBox` 与 `ComboBoxItem`、`Slider`、`ScrollBar`、`ProgressBar`。支持 `local:` 下的 `MyButton`、`MyExtraTextButton`、`MyTextButton`、`MyIconButton`、`MyIconTextButton`、`MyListItem` |
| 旧名称 | [别名表](../Backend/Home/CustomHomeDocument.Compatibility.cs)包含 `LauncherMarkup*` 和旧输入控件 `My*` 的具体名称，接受 `IsSwaped`、`Checked`、`MinValue`、`MaxValue` 等旧拼法。`MyTextBox` 的 `x:Name` 不注册名称或变量 |
| 属性 | 尺寸、边距、对齐、可见性、可用状态、透明度、提示、网格位置与跨度、标题、正文、字号、字重、前背景色、边框、图片、按钮图标、`CanSwap`、`IsSwapped`、`IsExpanded`、`IsChecked`、`IsSelected`、`SelectedIndex`、`Minimum`、`Maximum`、`Value` 等。准确名单见 `Members`。按控件取值，尺寸有上限，样式只迁移可表达的部分 |
| 事件 | `EventType` 和固定 `EventData` 支持刷新主页或页面、打开本地帮助、弹出窗口、经确认打开网页或复制文本。按钮、可点击列表项、勾选、单选及单行输入回车可以触发。输入内容不拼入事件。组合事件、启动游戏、执行命令、打开文件、下载及无效网址停用并提示 |
| 令牌 | 文本支持 `{date}`、`{time}`、`{hint}`、`{pcl_build_type}` 和 `{pcl_version}`（预览程序集版本）。属性中的 `{variable:名称:默认值}` 及旧拼法 `varible` 只取默认值。`{}` 可转义标记。颜色可引用 `ColorBrush1` 至 `ColorBrush8` 的静态或动态资源 |
| 资源 | `pack://application:,,,/images/Blocks/Grass.png` 等 13 个已嵌入方块图标，按实际大小写解析。`Logo` 也接受受限的矢量数据。外部图像和缺图显示占位或省略并提示。禁止主页自行加载远程资源及本机任意资源 |

文件上限 2 MiB，含包装根节点最多 768 个元素、深度 24、每节点 36 个属性、单属性或正文 16384 字符。拒绝目录链接、文件链接、DTD、处理指令、未知控件和属性。解析失败不会执行部分页面。

[仓库样例](../../../Plain%20Craft%20Launcher%202/Resources/Custom.xaml)用于回归历史标签。旧主页里可执行的示例会按上表停用。可用 `FullyQualifiedName~CustomHomeTests` 局部检查解析，Windows 窗口用例另验预览、应用、交互和错误恢复。
