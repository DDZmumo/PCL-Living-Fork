# 从 SwiftUI 实验版迁移

本说明对应[固定实验版](https://github.com/DDZmumo/PCL-Living-Fork/tree/58ee3737e3e42649b3974fc0ae5c957619085f18/macOS/PCLLF.SwiftUI.Core)。ModernOnly 不启动 SwiftUI、实验版命令进程或旧更新器。首次启动不会扫描或接管实验目录。

| 旧来源 | 处理 |
|---|---|
| 用户的 `Library/Application Support/PCL Living Fork Mac/workbench-v1.json` | 「设置 → 通用 → 导入设置 → 从本机 Mac 实验版导入」，或手动选择同名 v1 文件，上限 4 MiB |
| 实验版「导出设置」的 JSON 或 `SettingsBackups/before-import-*.json` | 选择 Mac 实验版设置，读取 `format=PCLLF-macOS`、`schema=1`、`values`，上限 131071 字节 |
| 同目录的 `Minecraft`、`Minecraft/.workbench`、自选卷、`runtime`、`PCLLF Cache` | 不迁移。关闭使用该目录的其他启动器，先备份实例，再手动添加游戏目录和选择 Java |
| 钥匙串服务 `org.pcllf.workbench.macos.*` | 不访问 Microsoft、Yggdrasil、LivingAgent、CurseForge 和启动设置条目。请在预览版重新授权。无需导出密码或令牌 |

1. 先选来源，预检会显示路径、格式、预备导入的字段名称和保留数量。只填充目前仍为默认值的选项。拒绝链接、未知格式、重复字段、越界值、目录替换和预览后被修改的来源。取消不会写入。
2. [字段表](../Backend/Settings/MacSettingsImport.Fields.cs)涵盖语言、视觉与窗口动效、侧栏、透明度、背景布局、游戏尺寸、实例隔离、模组检查、提醒、最近存档、游戏中文、启动日志、分页和公告。无法一一对应的值保持原状。账号、密钥、路径、命令、服务地址和授权均不导入。
3. 确认后，允许导入的字段和这些字段的前后值作为一次 `workspace.json` 原子更新提交。当前配置若被其他窗口修改或无法写入，会保留磁盘原件并还原内存。不会另外复制整个旧设置文件。语言在重启后生效。
4. 有记录时改为显示「回退 Mac 实验版设置」。预览回退后确认，只恢复仍与导入值相同的字段，保留之后修改的字段和其他偏好，同时清除记录。回退后可重新预检。旧实验版始终读取自己的原文件。

仅使用隔离副本验证迁移。测试过滤器为 `FullyQualifiedName~MacSettingsImportTests`。磁盘或安装包回退另见[安装说明](INSTALL.md)。
