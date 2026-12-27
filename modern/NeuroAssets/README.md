# Neuro-sama 与 Evil 主题素材

本目录提供特别版使用的视觉素材和本地渲染组件。构建命令见[仓库首页](../../README.md#自行编译)。普通构建流程从 [Contents.props](Contents.props) 中读取相对文件名和校验值，生成资源程序集。用 `-NeuroScene -Slim` 发布时，资源和启动器会进入同一个 EXE。

## 壁纸

| 《你的构成》 | 《Machine Love》 |
| --- | --- |
| ![你的构成](Content/Presets/composition.jpg) | ![Machine Love](Content/Presets/machine-love.jpg) |
| [创意工坊 3853784226](https://steamcommunity.com/sharedfiles/filedetails/?id=3853784226) · [场景目录](Content/Presets/3853784226) | [创意工坊 3523482736](https://steamcommunity.com/sharedfiles/filedetails/?id=3523482736) · [场景目录](Content/Presets/3523482736) |

感谢原画 [@lingyouzzz](https://x.com/lingyouzzz)、动态制作 [@_shinbaru](https://x.com/_shinbaru) 与社区参与者。两套场景都保留了原始图层和粒子配置。打包时去掉了本机工程路径，用 FFmpeg 为《你的构成》和《Machine Love》分别生成 1762 × 900 和 1920 × 1080 的无音轨视频。每个场景只保存一份视频。

特别版构建脚本会用 [Brotli 无损压缩](../../scripts/Compress-NeuroResources.ps1)《你的构成》的场景包和 WebWallGL 脚本，读取时按需解压。哈希清单始终校验压缩前的原始资源。启动无人机与 PCLLF 标志按界面实际解码尺寸打包，仓库原图保持不变。

## 立绘、桌宠与侧栏插画

<p align="center">
  <img src="Content/Companions/neuron/shime1.png" width="100" alt="Neuron">
  <img src="Content/Companions/eviling/shime1.png" width="100" alt="Eviling">
</p>

- [双子立绘、封面与插画](Content/Postcards)的作者及原帖见[来源清单](Content/Postcards/CREDITS.txt)。在启动器里把鼠标停在侧栏小窗上也可以查看画师 ID。仓库保留原图，EXE 仅使用[显示副本](Display/Postcards)，侧栏插图宽 768 像素，透明立绘宽 1360 像素。
- [桌宠帧](Content/Companions)由 Paccha 绘制，取自 NeurolingsCE 的 Neuron 和 Eviling 素材包。原目录标注 CC BY-NC-SA 4.0，详见[桌宠署名与许可](Content/Companions/CREDITS.txt)。
- [开场双子插画](../Main/NeuroScene/Twins.png)、[无人机](../Main/NeuroScene/Drone.png)和 [Neuro-sama 标志](../Main/NeuroScene/NeuroLogo.png)由启动器主程序集直接引用。

## 维护与许可

仅在维护素材时才需要重新处理原始文件。常规编译直接使用仓库中的成品。以下命令在仓库根目录执行，要求 PowerShell 7.2+、FFmpeg、ffprobe 和两份受支持的本机场景。首次准备时会联网获取并校验缺少的插画、桌宠包与 WebWallGL。

```powershell
.\scripts\Prepare-NeuroAssets.ps1 -Assets .\artifacts\NeuroSource
.\scripts\Optimize-NeuroScenes.ps1 -Source .\artifacts\NeuroSource -OutputDirectory .\artifacts\NeuroScenes
.\scripts\Optimize-NeuroPostcards.ps1 -Source .\artifacts\NeuroSource\Postcards -OutputDirectory .\artifacts\NeuroPictures
```

审核画质、来源和署名后，再同步文件和 [Contents.props](Contents.props) 中的校验值。若视频编码器版本变化，还需核对 [NeuroScenePlayer.cs](../Main/NeuroScene/NeuroScenePlayer.cs) 内的包大小和哈希。不要提交个人配置或绝对路径清单。

WebWallGL 与 WebView2 的许可分别见 [WebWallGL LICENSE](Content/WebWallGL-LICENSE.txt)、[WebView2 LICENSE](Content/WebView2-LICENSE.txt) 和 [WebView2 NOTICE](Content/WebView2-NOTICE.txt)。角色、标志、壁纸、封面和插画的权利归各自权利人所有。启动器源码的 MPL-2.0 许可不覆盖这些素材，署名不代表获得再分发授权。
