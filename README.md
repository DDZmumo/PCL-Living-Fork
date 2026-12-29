# PCL Living Fork for macOS

这个分支面向 Apple Silicon 和 macOS 13 及以上系统。界面使用 SwiftUI 和 AppKit，游戏业务调用共享的 C# 核心。仅提供现代工作台。

- [使用与构建](macOS/README.md)
- [功能迁移对照](macOS/PARITY.md)
- [Windows 与 Mac 的 32 组迁移复核](docs/MACOS_GAPS.md)
- [原生控件对照](macOS/CONTROLS.md)
- [模块与依赖关系](docs/ARCHITECTURE.md)

## 本地构建

安装完整 Xcode、.NET 10 SDK、JDK 17 或更高版本和 Python 3 后，从仓库根目录运行以下命令。

```sh
git submodule update --init --recursive
./macOS/build.sh test
./macOS/build.sh release
open dist/macos/PCLLF.app
```

[Swift 包](macOS/Package.swift) 的独立库产品为 `PCLLF.SwiftUI.Core`，模块名为 `PCLLFSwiftUICore`。[Mac 解决方案](PCL-Living-Fork.macOS.slnx) 仅包含 Mac 主机、共享核心及测试。完整构建还会打包资源和 .NET 运行时。

运行 `python3 macOS/Tools/SourceBundle.py` 可生成独立源码包。旧 Windows 工程和样式留在 [Windows/](https://github.com/DDZmumo/PCL-Living-Fork/blob/da77cbfcdf8bbf4a06c7796d00abd5859db157cc/Windows/README.md) 供对照，不参与 Mac 构建和交付。

请阅读 [项目声明](NOTICE.md) 和 [第三方许可](THIRD-PARTY-NOTICES.md)。
