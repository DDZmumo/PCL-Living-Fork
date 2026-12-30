# 隐私政策

PCL Living Fork · Privacy policy · 2026 年 12 月 30 日

本政策说明 PCL Living Fork（PCL-LF）桌面启动器及其[官网](https://pcllf.ddzmumo.top/)如何处理信息。本页按 Windows 版 1.8.4 和当前主线整理。项目由 DDZmumo 维护，隐私联系邮箱为 [ddzmumo@qq.com](mailto:ddzmumo@qq.com)。不同版本、界面和整合包配置的选项可能不同。

**下载前请留意**　启动器已移除原有的匿名遥测上报，不会自动向本项目或原 PCL 作者发送该类统计和错误报告。启动器仍有联网功能。默认开启的更新检查和启动前模组依赖检查，可能在你没有手动点击「检查更新」或「搜索」时访问外部服务。

## 首次使用前可以怎么选

- **启动器更新**　如不需要后台检查，在「设置 → 更新」关闭「自动检查更新」。手动打开更新页或查询版本仍可能联网。
- **模组依赖**　在启动选项里可关闭「检查模组依赖」。只关闭「自动补全依赖」仍可能查询平台。关闭启动前检查后，需自行核对缺失或冲突的模组。资源管理、下载和手动更新有各自的联网流程。
- **账号与助手**　可跳过登录，或在适用场景使用离线角色。LivingAgent 默认关闭。离线角色仅改变登录方式，其他联网功能仍可工作。
- **联网内容**　不需要外部主页时，可选空白或本地主页。仅打开可信来源的主页、整合包、模组和扩展。自定义内容可能另行联网或执行操作。

## 什么时候会发送哪些信息

联网时，接收请求的服务器、镜像、内容分发网络或代理通常可以看到来源 IP 地址、请求时间、请求的资源路径和客户端信息。选择镜像、代理或第三方服务后，请同时查看相应服务的规则。

### 登录和角色

微软登录会与 Microsoft、Xbox 和 Minecraft 服务交换授权码或令牌，并获取游戏授权、角色名、UUID 和皮肤等资料。登录状态可能在以后启动时刷新。请只在微软的授权页面输入微软账号密码。外置登录会向你选择的认证服务器提交验证所需的账号、密码或令牌。离线角色的名称、UUID 和本地皮肤保存在设备上。连接游戏服务器时，游戏还会按联机协议提供角色和连接信息。

### 版本、下载与依赖检查

检查启动器更新会访问 GitHub 或 CNB 等发布源。查询或安装游戏、Java、加载器、模组及其他资源时，会根据功能向相应平台或镜像发送搜索词、项目或文件 ID、游戏和加载器版本、系统架构、所需文件路径等信息。

模组匹配和前置核验可能向 Modrinth、CurseForge 或 MCIM 发送文件哈希、指纹及版本条件。这些标识可能让接收方推断你安装了哪些模组。常规匹配使用文件标识，无需上传整个 mods 目录。核对候选时可能下载参考文件并在本地读取元数据。

### 联机、主页和第三方内容

使用陶瓦联机时，联机服务、公共节点及对端可能处理房间标识、网络地址、端口和连接状态。网络诊断会联系公共节点或 STUN 服务器，用于判断连通性和 NAT 类型。请只向可信的人分享房间码。使用联网主页、远程图片、资源翻译或自定义下载地址时，请求会到达相应的内容提供者。

### LivingAgent 与诊断

启用助手后，发送的提问、相关会话上下文、选中的附件、诊断报告及工具返回内容可能传到你配置的模型、搜索或扩展服务。调用接口时会使用相应的 API 密钥。模型列表查询、连接测试和联网工具也可能单独发出请求。

崩溃分析提供可编辑的报告预览及目标服务地址。请在确认发送或加入队列前删去私人信息。希望仅在本机排查时，选择「仅本地检查」，或使用本机模型并关闭联网工具、云端搜索和外部扩展。使用本机模型并不会阻止独立工具联网。

### 反馈和公开分享

日志、崩溃报告、截图及导出的整合包可能包含用户名、本机路径、服务器地址、聊天内容或其他个人信息。即使工具已进行部分脱敏，也请在分享前自行检查。提交到公开 GitHub Issue 的内容可能被任何人查看或复制。涉及个人信息时请直接发邮件，不要在公开页面发送凭据。

## 本机保存、保留与删除

- **本机数据**　设置、账号会话、收藏、皮肤、实例路径、资源索引、下载缓存、日志、聊天记录、备份和还原点可能保存在启动器或游戏目录、用户配置目录、缓存目录或 Windows 注册表中。备份或导出副本可能保留已从原位置删除的信息。
- **敏感数据**　Windows 版 LivingAgent 使用当前 Windows 用户的 DPAPI 保护聊天记录和模型、搜索服务密钥。不要分享 `agent-config.json`、账号配置或完整启动器数据目录。不要假定所有缓存、日志和备份都经过加密。
- **保留期限**　不同类型的数据按各自的轮换、清理设置或手动删除操作保留。只删除 EXE 不会清除所有数据。第三方服务的保存期限由其规则决定。
- **管理方法**　可在对应功能中退出或移除账号，删除聊天、收藏和备份，或清理缓存。若凭据泄露，请在签发服务中撤销或更换。手动清理前请先退出启动器并备份需要保留的存档。删除本地副本不会删除已发送给其他服务的数据。

## 官网、下载和签名

访问官网时，网站服务器会记录访问日志，包括来源 IP、所请求的页面或资源、时间和响应状态。官网使用浏览器本地存储记住下载源，使用会话存储缓存公开发行信息。可以在浏览器中清除本站数据。官网通过缓存接口获取公开版本信息，其他部署可能直接访问 GitHub。官网使用[阿里云](https://www.aliyun.com/)提供的云服务器。点击下载或外部链接会连接到相应站点。

SignPath 处理的是项目提交的构建文件、构建来源和签名请求信息。用户正常运行启动器不需要向 SignPath 提交游戏账号、存档或日志。详见[代码签名政策](CODE_SIGNING.md)。

## 相关服务的隐私说明

- 账号与游戏服务　[Microsoft、Xbox 和 Minecraft](https://www.microsoft.com/zh-cn/privacy/privacystatement)。
- 版本发布和反馈　[GitHub](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement)、[CNB](https://docs.cnb.cool/zh/saas/privacy.html)。
- 资源服务　[Modrinth](https://modrinth.com/legal/privacy)、[CurseForge / Overwolf](https://www.overwolf.com/legal/privacy/)。
- 网络和签名服务　[Cloudflare](https://www.cloudflare.com/privacypolicy/)、[Google](https://policies.google.com/privacy)、[SignPath](https://signpath.io/privacy-policy)。
- 下载镜像、外置认证、陶瓦联机、公共 STUN 节点、模型、搜索和 MCP 扩展的服务商因配置而异。请查阅实际使用方的隐私说明。游戏、模组或第三方服务器在运行中自行处理的数据由各自的运营者负责。外部服务可能在你所在地区以外处理数据。

## 联系与更正

需要了解、更正或删除项目维护者能够管理的信息，请发邮件至 [ddzmumo@qq.com](mailto:ddzmumo@qq.com)，说明相关功能、日期和可定位记录的最少信息。不要发送密码、密钥或完整令牌。若信息只保存在你的设备或第三方账号中，维护者无法直接代为删除。政策调整会在此页公布。

## English summary

Automatic update checks and pre-launch mod checks are enabled by default. You can turn them off in update settings and launch options respectively. Providers may receive network metadata, search terms, version queries and file fingerprints. LivingAgent is opt-in. Messages, attachments, diagnostics and tool results may reach configured services. Local records, exported copies and third-party data must be managed separately. Contact [ddzmumo@qq.com](mailto:ddzmumo@qq.com) for privacy requests.
