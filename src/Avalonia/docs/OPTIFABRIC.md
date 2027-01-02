# A3-08 · OptiFabric 首次重映射停滞

只在 Minecraft 1.20.1、Fabric API 0.92.13+1.20.1、OptiFabric 1.14.3、OptiFine HD U I6 这一组中复现。测试的三个 Loader 里，0.16.10 能通过重映射。遇到相同情况时先保留原实例，在新实例中选择 0.16.10 对照。确认其余模组支持所选 Loader，保留启动前依赖检查。如果需要新版 Loader，可另建一个不装 OptiFine 与 OptiFabric 的实例验证。

## 复现条件

1. 为每个 Loader 准备独立的干净目录。使用同一个 Java、游戏 JAR、库和模组。初始目录不含 `.fabric`、`.optifine` 缓存，不清除在用实例的文件。三个 Loader 均使用 [Fabric 版本配置](https://meta.fabricmc.net/v2/versions/loader/1.20.1)，随版本变化的 ASM、Mixin 和 Loader 保持对应的官方组合。
2. 选相同的启动参数、账号模式和 2048 MiB 内存。收集完整进程输出，记录重映射开始、补丁完成、LWJGL 和就绪时间。看到 `Found existing patched optifine jar` 时为热缓存，不能作为首次重映射结果。
3. 如卡住，在相隔约 30 至 45 秒的两个时间点，用同用户的 JDK 工具 `jcmd <该测试进程的 PID> Thread.print`，或在 Linux 对该测试 JVM 发 `SIGQUIT`。仅在自己的测试实例采样。不要上传完整日志、线程栈、账号或命令行。
4. 在仓库根目录用 `python tests/Avalonia/Scripts/check_optifabric_log.py <本地日志>` 提取布尔量和次数。`mixin_waits` 统计同一份快照中，执行重映射并等待 Future 的线程与载入类的映射线程分别持有、等待同一个 MixinTransformer 监视器的次数。缺少线程栈或日志被截断时，零次不能排除故障。

## 本轮证据

在 `dd70449d` 的 Avalonia 后端下使用 Debian 13 x64、OpenJDK 21.0.13、Xvfb、软件 OpenGL、隔离文件系统与断网会话。校验官方客户端、库、索引和日志配置。只取启动到渲染所需文件，没有补全音频等资源。三个独立目录分别经 `ValidateFabricProfile`、`MergeVersion`、`DesktopGameProfile.Read`、`GameLaunchService.RunAsync` 的试玩模式启动，均通过模组检查。每组一次冷启动，单位为启动请求后的秒数。

| Fabric Loader | ASM | Fabric Sponge Mixin | 开始重映射 | 结果 |
| --- | --- | --- | ---: | --- |
| 0.16.10 | 9.7.1 | 0.15.4+mixin.0.8.7 | 13.25 | 19.94 完成 412 个类，28.31 LWJGL，33.03 就绪 |
| 0.18.4 | 9.9 | 0.17.0+mixin.0.8.7 | 12.68 | 59.83 与 101.87 两份线程栈均命中同一等待关系，未进入窗口阶段 |
| 0.20.1 | 9.10.1 | 0.17.5+mixin.0.8.7 | 14.83 | 60.16 与 102.22 两份线程栈同样命中，未进入窗口阶段 |

另取一份新目录，直接使用 0.18.4 官方配置的 `KnotClient`、JVM 选项与 61 项类路径运行 `--demo`，无需 .NET 进程，仍复现相同的等待关系。各组均在取得观测结果后人工终止，未评测游戏内玩法、正常退出或 Windows WPF 同机对照。

- `main` 在 Mixin 初始化中持有 `MixinTransformer`，从 `OptifineSetup.remapOptifine` 进入 `TinyRemapper.apply` 后等待 `CompletableFuture.join`。
- TinyRemapper 异步分析线程通过 `KnotClassDelegate` 加载类时要取得同一监视器。其余分析线程也在等待类加载锁。两者形成循环等待。这是 JVM 内该组组件的兼容问题，无法单独归因给任意一个库。通过与停滞的三组都有 `Failed to preload … Propagator`，不能单独据此判断。
- 安装页只在选中对应组合时提示。启动时只在该实例的日志同时出现目标模组版本、重映射开始且尚未完成时，才在已有的 60 秒未就绪提醒中给出建议。该提示不会自动结束进程、跳过依赖检查或改动版本。

| 输入文件 | 复现用 SHA-1 |
| --- | --- |
| fabric-api-0.92.13+1.20.1.jar | `075a98bb7ad393f2965f10a129302074e1d61074` |
| optifabric-1.14.3.jar | `e0818735cc2272ff7704e7a6d28d38d154e65f37` |
| OptiFine_1.20.1_HD_U_I6.jar | `227914ab1037762eae44a2e66a568b87d7a02365` |

[上游 OptiFabric 1.14.3 的重映射过程](https://github.com/Chocohead/OptiFabric/blob/d9a13f3b8dec9396c239315db646781bba53d6cf/src/main/java/me/modmuss50/optifabric/mod/OptifineSetup.java#L182-L184) · [提示条件](../Backend/Logs/OptiFabricRemapping.cs) · [分段日志、缓存及版本测试](../../../tests/Avalonia/Backend/Launch/OptiFabricTests.cs)
