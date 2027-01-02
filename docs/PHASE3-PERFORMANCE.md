# A1-01 · Windows 现代工作台同机对照

两次采样分别在一台 Windows Server 2025 x64 虚拟机上交替运行 WPF 与 Avalonia。每轮系统版本 10.0.26100，4 个逻辑处理器，.NET 10.0.16，100% 缩放，1005 × 634 DIP，浅色、默认背景、开启动画。两端均用离线 Steve 和 1.21.1 样例，隔离配置。各轮第一对按 WPF、Avalonia 顺序，第二对反向，第三对恢复原顺序。

- [优化前的 6 次原始记录](evidence/avalonia/ef258ae4-windows.json)来自 [ef258ae4 的 CI](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53266196383)。
- [优化后的 6 次原始记录](evidence/avalonia/9fbfd704-windows.json)来自 [9fbfd704 的 CI](https://github.com/DDZmumo/PCL-Living-Fork/actions/runs/53267840471)。该轮独立采样步骤成功。另一项随包检查错误地假定在用户取消后也会创建配置目录，后来由 `94022bbe` 改为重叠启动两个用户配置。
- 两轮来自不同虚拟机。适合比较同一轮两端的差异，以及同一操作触发的分配。首次指这次作业中该宿主的首次执行，重复为后两次的中位数。机器未重启，也没有清文件缓存、重置系统工作集或强制运行额外 GC。

## 最近一轮

下表耗时用毫秒，内存用 MiB。进程到可操作含测试程序的初始化及样例准备。窗口到可操作从构造工作台前开始，到首页可见、能接收输入、启动反馈已消失且收到下一次 UI 绘制回调为止。WPF 直接注入样例视图，Avalonia 扫描临时工作区并确认选中项。两端工作量有差别。

| 宿主 | 次数 | 进程到可操作 | 窗口到可操作 | 空闲私有提交 | 空闲工作集 | 空闲 CPU（单核 100%） |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 现代 WPF 首次 | 1 | 3966 | 1593 | 119.29 | 209.51 | 10.93% |
| Avalonia 首次 | 1 | 3104 | 2206 | 148.52 | 254.63 | 0.00% |
| 现代 WPF 重复 | 2 | 1958 | 708 | 120.36 | 209.56 | 6.77% |
| Avalonia 重复 | 2 | 3116 | 2238 | 152.66 | 257.54 | 0.26% |

启动后等待 2 秒再取 3 秒空闲段。系统、外观、下载、实验设置顺序循环 3 次，各页至少 350 毫秒。统计每次进程 12 次导航的 CPU 总毫秒与托管分配量。首回调取每次切页开始到下一次回调的中位数，其余间隔衡量 UI 调度。WPF 用不同的 RenderingTime，Avalonia 用 RequestAnimationFrame。未测 GPU 呈现时间或实际显示器刷新率。

| 宿主 | CPU 总毫秒 | 总分配 MiB | 首回调 | 间隔中位数 | 间隔 P95 | 导航后私有 1.5 秒 / 10 秒 | 最小化后恢复 | 恢复后私有 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 现代 WPF 首次 | 3875 | 42.65 | 26.06 | 19.99 | 22.11 | 143.74 / 118.09 | 44.87 | 126.18 |
| Avalonia 首次 | 13375 | 82.84 | 64.89 | 52.80 | 84.27 | 276.83 / 223.16 | 66.01 | 244.53 |
| 现代 WPF 重复 | 3742 | 42.93 | 46.70 | 19.89 | 24.49 | 134.23 / 118.64 | 45.86 | 125.40 |
| Avalonia 重复 | 13781 | 82.93 | 78.76 | 55.41 | 77.56 | 277.76 / 224.79 | 85.09 | 243.72 |

`minimized` 的 1.8 秒、恢复后 1.5 秒及每次单页的工作集、托管堆、完整 GC、句柄、CPU 和逐帧回调均保留在原始数据中。真实游戏抢占前台、长时间失焦、挂起、恢复以及开机冷启动尚需同机实测。

## 已定位的成本

[外观设置](../src/Avalonia/Modern/Views/Settings/SettingsPages.Appearance.cs)原来在首屏就生成音乐、主页和功能隐藏的全部控件。X11 同尺寸实窗上，三块共 627 个可视元素，位于首屏下方。现在接近视口、滚动、获取焦点或无障碍查询时才加载。关闭旧页后到达的请求无效。隐藏项只在切换动画时构造双层图标。局部复测覆盖滚动到底、键盘焦点、自动化访问，以及退出页面后触发旧滚动事件。

| 重复样例中位数 | WPF 前 / 后 | Avalonia 前 / 后 |
| --- | ---: | ---: |
| 外观单页分配 MiB | 2.83 / 2.83 | 14.48 / 6.46 |
| 导航总分配 MiB | 42.88 / 42.93 | 109.70 / 82.93 |
| 导航后静置 10 秒私有提交 MiB | 148.36 / 118.64 | 266.21 / 224.79 |

外观首屏分配降低约 55%，脚本不向下滚动，下方控件的部分开销会推迟至实际使用时。连续导航总分配降低约 24%。两端私有提交都随机器变化，不能把全部内存变化归给这次修改。新样例中 Avalonia 静置后仍多约 106 MiB，切页 CPU 和回调间隔也高于基线。原始记录能看到托管分配和回收，无法据此区分原生图形缓存、字体及运行时各占多少。没有认定性能已达标。

## 复测

在独占 Windows x64 桌面设置 `JAVA_HOME` 为 JDK 21，使用 [工作流](../.github/workflows/avalonia.yml) 中的 `[window-sample]` 步骤。只执行 WPF 的 `glass-window` 组，另一端发布引用同一个 Windows 宿主的自包含测试程序。两个测试入口都使用独立数据，避免触碰日常实例。用户实际下载的发布包另由 [check_package.py](../tests/Avalonia/Scripts/check_package.py) 启动检查。

```powershell
dotnet build tests/PCLLF.Native.Facade.Tests -c Release -p:RunAnalyzers=false -m:1
dotnet publish tests/Avalonia/Windows -c Release -r win-x64 --self-contained true -p:PCLLFPortablePreview=true -o "$env:TEMP/ava-window-sample"
python tests/Avalonia/Scripts/Windows/measure_windows.py --avalonia "$env:TEMP/ava-window-sample/PCLLF.Desktop.Tests.exe" --trials 3 --output "$env:TEMP/paired-new.json"
```

在任意系统上复算最小值、中位数和最大值可用 `python3 tests/Avalonia/Scripts/Windows/measure_windows.py --report-only --output docs/evidence/avalonia/9fbfd704-windows.json`。采样逻辑见 [WindowSampling.cs](../tests/Avalonia/Fixtures/WindowSampling.cs) 和 [WPF 渲染回调](../tests/PCLLF.Native.Facade.Tests/WindowSamplingChecks.cs)。
