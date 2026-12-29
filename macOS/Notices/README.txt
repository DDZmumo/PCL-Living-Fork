PCL Living Fork 1.8.3　macOS arm64 测试版

原作 Plain Craft Launcher 作者为龙腾猫跃及原项目贡献者。
原作者赞助入口 https://meloong.com/afd/a/LTCat
PCL Living Fork 上游发布页 https://github.com/DDZmumo/PCL-Living-Fork/releases/tag/v1.8.3
上游提交 307832057b0d1f83021dfd174afaa8378f998f9d
MeloongCore 提交 c774ae4c85fd94e0eaa171db21e78a65870df19b

原作与衍生代码、图标、壁纸及其他资产各有其权利归属，请查阅 LICENCE、NOTICE.md、
THIRD-PARTY-NOTICES.md、licenses/ 和 docs/licensing-audit.md。上游完整清单包含
Windows 构建使用的组件。MacCore-dependencies.txt 记录本次 .NET 发布所用程序集。
dotnet/ 保存当前自包含运行时的授权及第三方声明。HMCLTransformerDiscoveryService.zip
保留上游附带的 HMCL 对应源码和编译说明。未改动的 Java 辅助资源按上游项目编入 PCLCS.dll。
在 macOS 上是否调用这些资源取决于对应功能的适配情况。

适配代码位于随附源码包的 macOS/ 目录。标有 SPDX-License-Identifier: MPL-2.0 的独立新增
代码按 Mozilla Public License 2.0 提供。上游代码、从中提取的处理逻辑及资源保留原有许可。
本次更改包括 macOS 窗口和控件、路径与进程适配、Apple Silicon Java 启动、数据桥接、
Cubiomes 的 macOS 动态库编译与测试打包。未更改上游工作树中的原始文件。

Forge 和 NeoForge 安装器及其处理工具由用户选择对应版本后按需获取。用于调用对应版本
映射库的本地辅助类源码位于 macOS/Tools/NormalizeMappings.java。安装包不包含游戏、
映射表或已生成的加载器补丁。官方安装器信息请参阅
https://github.com/MinecraftForge/Installer
https://github.com/neoforged/Installer

种子探索器使用 Cubitect/cubiomes 53b86c8bee85806347d3051b2f43d7ca206f7aba 和
ca9fcb4e2b4f29a88b15a19fe1f00a73bf503ec2 的 btree215.h。源档、校验值和 macOS
编译脚本见 macOS/Vendor、macOS/Tools/build-map.py、native/cubiomes_bridge。
可选联机组件 Terracotta 由用户触发时另行下载，安装包内不含该程序。
https://github.com/burningtnt/Terracotta/releases/tag/v0.4.2

请在分发时一同提供本次构建的源代码、原始署名和完整许可文件。
