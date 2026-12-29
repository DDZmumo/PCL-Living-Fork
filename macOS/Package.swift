// swift-tools-version: 5.9
// SPDX-License-Identifier: MPL-2.0
import PackageDescription

let package = Package(
    name: "PCLLF",
    platforms: [.macOS(.v13)],
    products: [
        .library(name: "PCLLF.SwiftUI.Core", type: .static, targets: ["PCLLFSwiftUICore"]),
        .executable(name: "Workbench", targets: ["Workbench"])
    ],
    targets: [
        .target(name: "PCLLFSwiftUICore", path: "PCLLF.SwiftUI.Core"),
        .executableTarget(name: "Workbench", dependencies: ["PCLLFSwiftUICore"], path: "App")
    ]
)
