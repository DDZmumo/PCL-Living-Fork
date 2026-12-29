# Mac 工作台资源与许可来源

`HomePresets.json` 收录主线 LauncherHomepage.Presets 中可直接加载的 HTTPS 入口。访问社区主页需要用户选择并确认。没有内嵌第三方网页内容。`Guides.json` 参照主线帮助分类，正文按 Mac 实际操作编写。

图像与矢量来自 PCL Living Fork 的 `6ac1ed8cdcc9a340db4b2e9902de1a53f68ae36d`。下表标注历史提交 `da77cbfc` 中的对照位置。查询原始提交时，去掉路径开头的 `Windows/`。Mac 工程在本地读取本目录中的静态文件。各项图形、品牌和商标沿用原权利人的许可和署名。

## 图像

`Images/` 沿用原稿 `Windows/modern/Main/Images/` 的分类。

- `Branding/` 中的 PCLLF.svg 与 PCLLF.png 由维护者于 2026 年 11 月 16 日提供。应用使用原始 PNG 绘制图标，保留 SVG 原稿。现代工作台默认使用窗后磨砂，不加载经典界面的昼夜插画。
- `Blocks/` 包含版本与加载器图像。`Skins/Steve.png` 用于默认离线角色。`Heads/` 包含 LTCat、DDZmumo 和 HerobrineXia 的头像。
- `Links/SOURCES.md` 逐项记录友情链接图标的项目、源地址及许可，在应用资源中保留相同文件。Prism Launcher 标志由 Prism Launcher Contributors 提供，采用 [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/) 许可。

## 侧栏

`Sidebar.json` 中的每个条目使用目标图标名、原图 viewBox、绘制样式和 SVG 路径。修改时可直接编辑此清单。`Tools/Sidebar.py` 生成 96 × 96 的单色模板，由 AppKit 根据前景色绘制。

| 图标 | 上游来源 |
| --- | --- |
| DockUpdate、DockEnable、DockDisable、DockDelete、DockCancel | `Windows/modern/Main/Glass/GlassSelectionDock.cs` |
| DockLock、DockUnlock | `Windows/PCLLF.WPF.Core/Resources/ResourceLockArtwork.cs` |
| Launch、Download、Links、Personalization、System、Help、About、Logs、Toolbox | `Windows/modern/Main/Glass/GlassSidebarIcons.cs` |
| Java | `Windows/modern/Main/Glass/GlassJavaGraphics.cs` 的 Icon |
| Sync | `Windows/modern/Main/Modules/Base/ModBase.cs` 的 IconButtonPersonalSettings |
| Setup、Save、List、Open、Refresh、User | `PCLCS/Foundation/LegacyBaseIcons.cs` 的同名 IconButton 常量 |
| Copy、Keyboard | `Windows/modern/Main/Glass/InstanceSidebarIcons.cs` |
| Install、Mod、Pack、DataPack、Map、ResourcePack、Shader | `Windows/modern/Main/Application/ResourceBrowserCatalog.cs` |

Copy 图标来自 Alexander Kahlkopf 的 [iconmonstr Copy 2](https://iconmonstr.com/copy-2-svg/)，遵循 [iconmonstr 许可](https://iconmonstr.com/license/)。Keyboard 图标来自 Paweł Kuna 的 [Tabler Icons](https://github.com/tabler/tabler-icons/tree/ed177a085b652fe04ec4f37ced867c94621e7840/icons/outline)，保留原有 24 单位坐标与 2 单位圆头描边。MIT 许可全文随应用置于 `Legal/Tabler-Icons-LICENSE.txt`。

## 随包声明

Mac 构建读取本目录的静态资源。下列路径相对本目录，应用内的对应文件位于 `Contents/Resources/Legal/`。

- `Legal/ThirdParty/JavaLaunchWrapper/` 保留 Java Launch Wrapper 1.4.4 的 MIT 许可、署名与来源记录。
- `Legal/ThirdParty/LwjglUnsafeAgent/NOTICE.txt` 记录 LWJGL Unsafe Agent 2.0 作者 Glavo 的署名与上游版本。Apache 2.0 全文在 `Legal/ThirdParty/Apache-2.0.txt`。
- `Legal/ThirdParty/dotnet-runtime-bundle/` 保存 .NET bundle 格式参考来源和 MIT 许可。构建时还会从实际发布的 .NET 运行时包复制其许可与第三方声明到 `Legal/dotnet/`。

根目录清单同时记录 Windows 对照工程中的第三方来源。Mac 应用没有打包该工程的 Markdig 库、HMCL Transformer Discovery Service 或其构建脚本。
