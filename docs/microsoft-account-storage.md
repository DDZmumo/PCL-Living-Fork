# 微软登录存储隔离

微软刷新令牌绑定用户与客户端，不能把不同 Client ID 的启动器缓存当作可互换数据。依据：[Microsoft identity platform refresh tokens](https://learn.microsoft.com/en-us/entra/identity-platform/refresh-tokens)。

内部设置名继续使用 `LoginMsJson` 和 `CacheMs*`，注册表存储由 `RegistryValueName` 映射为带 `_LF` 后缀的键，再由 LF 专用路由保存到 `HKCU\Software\PCL Living Fork`。共覆盖 13 个账号、令牌、资料、过期时间及升级标记，例如 `LoginMsJson_LF`、`CacheMsV2OAuthRefresh_LF`、`CacheMsV2Migrated_LF`。读取、保存、刷新、退出、重置与账号格式迁移均使用该路由。

升级后的首次启动会自动扫描旧 `Software\PCL` 和 `Software\PCLDebug`，仅按 `LfRegistryStorage.OwnedNames` 的精确白名单迁移已确认属于 LF 的值。先复制并核验所有目标值及注册表类型，再清理未被其他程序改变的旧值；目标已有数据优先。迁移失败时恢复已清理的源值，保留可恢复的数据并在后续启动重试。原始密文直接搬迁，继续使用已有 `Identify`，不改写官方身份种子。

不读取、覆盖或删除无后缀的共享微软凭据；旧私有存储中没有客户端来源标记的微软凭据也保留原样，不猜测导入。首次升级可能需要在 LF 重新登录一次。已有 `_LF` 缓存及明确的退出登录状态优先，不使用旧缓存复活账号。同一命名空间内的旧版缓存仍可按原有规则升级为 V2 格式。

其他账号与普通设置保留现有共享规则，游戏文件夹列表、`Identify`、登录类型等键不加后缀。账号写入继续使用设备加密与事务回滚，凭据不写入日志。该隔离防止本分支误用其他分支缓存，不改变微软服务本身的令牌过期与撤销规则。

专用节点还保存个人设置同步、最近存档、“更多设置”、LF 更新忽略标记和共享偏好迁移标记。未升级的旧 LF 不识别新节点；升级迁移为单向迁移，不向官方节点回写 LF 专用值以维持旧版同步。

`Test-MicrosoftRegistryIsolation.ps1` 和 `Test-Release.ps1` 仅在 GUID 注册表测试分支使用虚构密文，验证共享微软键不变、LF 保存/退出/重置、旧缓存排除、迁移幂等及失败回滚，不读取真实账号或请求微软服务。

## Avalonia ModernOnly 预览

默认登录只申请本次会话。选择「记住或恢复登录」并勾选记住账号才会额外申请 `offline_access`。恢复时手动选择账号，客户端标识或 Minecraft UUID 不符就停止。预览不会读取 WPF 注册表、SwiftUI 钥匙串或其他配置目录的凭据。

| 平台 | 预览凭据位置 | 不可用时 |
| --- | --- | --- |
| Windows | 用当前用户 DPAPI 保护，密文单独存放在配置目录的 `credentials` 下 | 检查当前用户、目录权限，或重新授权 |
| Linux | `libsecret-1.so.0` 访问桌面 Secret Service 默认集合 | 解锁密钥环或使用本次会话 |
| macOS | 登录钥匙串中 `org.pcllf.ModernPreview` 的通用密码项 | 允许钥匙串请求或使用本次会话 |

工作区只记录主动记住的玩家名、UUID 和客户端指纹。游戏访问令牌、设备码、外置登录密码均不写入工作区。刷新成功并确认账号选择后才替换系统中的刷新凭据。服务端拒绝旧授权时需重新登录，临时网络故障保留原项。退出或移除该账号会尝试删除本机授权，失败时保留移除入口。撤销应用对 Microsoft 账号的访问需在 Microsoft 账号管理页操作。

LivingAgent 的 API Key 使用独立条目。只有手动点击「存入系统」并确认后才会保存。读取时需匹配完整接口地址、协议和预览配置目录。切换服务不会自动读取密钥。卸载应用前可在账号页和模型设置中移除已存凭据。
