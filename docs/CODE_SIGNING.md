# Code signing policy

PCL Living Fork · 代码签名政策 · 2026 年 12 月 30 日

**当前状态**　PCL-LF 已通过 SignPath Foundation 项目资格审核，并已完成本体和更新兼容程序的测试签名。正式证书仍待签发。测试证书为自签名证书，不用于公开发行。1.8.4 的既有下载文件没有因此获得正式签名。

## 签名服务与适用范围

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

本政策适用于 [PCL Living Fork 官方仓库](https://github.com/DDZmumo/PCL-Living-Fork)构建的 Windows 启动器。正式签名启用后，具体哪些文件已签名，以[对应版本的发布说明](https://github.com/DDZmumo/PCL-Living-Fork/releases)和文件上的有效数字签名为准。旧版本、第三方修改版、模组、整合包、Java 和游戏文件不因使用本启动器而获得项目签名。

## 谁可以提交、审查和批准

- **Committers · 代码提交者**　[DDZmumo](https://github.com/DDZmumo)、[CosmicComplier](https://github.com/CosmicComplier)、[Hydrogen-Peroxide](https://github.com/Hydrogen-Peroxide)、[pumivicteap](https://github.com/pumivicteap)。
- **Reviewers · 代码审查者**　由上述具备仓库写入权限的维护成员审查外部贡献。涉及构建、更新或签名的变更，审查范围包括工作流、产物来源和校验步骤。
- **Approver · 正式签名审批人**　[DDZmumo](https://github.com/DDZmumo)。GitHub Actions 通过 CI builds 账号提交签名请求。正式签名策略要求一次人工批准，CI 账号不负责批准。
- **安全要求**　项目团队成员应在代码托管和签名平台上启用多因素认证。发现未经授权的签名请求时，应暂停相关发布并核查构建来源。

## 为什么有两个 EXE

普通版采用更新兼容程序时，首次安装的 ZIP 内是启动器本体。为兼容旧版自动更新，单独下载的 EXE 是更新兼容程序，里面嵌入了启动器本体。两者用途不同，完整文件的 SHA256 通常也不同。

普通版的两阶段签名流程先签署本体，再将已签名的本体及其摘要封入更新兼容程序，随后签署外层 EXE。构建会核对两层签名和内嵌内容，并对最终下载文件生成校验值。可查看[测试工作流](https://github.com/DDZmumo/PCL-Living-Fork/blob/f40661f9db04c4849dd30d2a9525c74e06e4d4ef/.github/workflows/signpath-test.yml)与[首次成功记录](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/52759286577)。

## 如何核验下载

1. 从[官方发布页](https://github.com/DDZmumo/PCL-Living-Fork/releases)确认版本号和文件名。若提供 SHA256SUMS.txt，在 PowerShell 中运行 `Get-FileHash -Algorithm SHA256 -LiteralPath '.\文件名'`，将“文件名”换成实际下载的 EXE 或 ZIP，按同名条目比对。
2. 如果发布说明标明该文件已签名，右键单击 EXE，打开「属性 → 数字签名 → 详细信息」，核对签名者与签名状态。下载的是 ZIP 时，先校验压缩包，再检查解压出的 EXE。
3. 如果摘要不符、签名无效或声称已签名却找不到签名，请暂停运行并重新核对来源。不要为了消除提示而安装测试证书或关闭系统防护。

## 联系与隐私

发现可疑文件，请将下载地址、版本、文件名和 SHA256 发至 [ddzmumo@qq.com](mailto:ddzmumo@qq.com)。请勿附带密码、访问令牌或未经处理的私人日志。签名涉及的是项目构建产物，不需要用户上传自己的游戏目录。数据处理说明见[隐私政策](PRIVACY.md)。

## English summary

Production signing is pending. The completed two-stage run used a self-signed test certificate. The committers listed above review external contributions. DDZmumo is the designated release approver. The signing workflow covers the Windows launcher and its legacy update bridge. See the [Privacy policy](PRIVACY.md) for data flows and user controls.
