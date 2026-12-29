// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

struct ToolsPage:View {
    @EnvironmentObject private var store:WorkbenchStore
    @State private var stopping = false
    let tool:Tool
    var body:some View {
        StackPage {
            switch tool {
            case .tasks:
                if let task = store.work {
                    Surface(title:"正在进行") {
                        HStack {
                            Text(task.title).fontWeight(.medium)
                            Spacer()
                            if task.canCancel {
                                Action(title:task.stopping ? "正在取消…":"取消任务") {store.cancel()}.disabled(task.stopping)
                            }
                        }
                        ProgressView(value:task.fraction).progressViewStyle(.linear)
                    }
                }
                if store.taskHistory.isEmpty && store.work == nil {
                    EmptyViewHint(symbol:"checkmark.circle",title:"当前没有任务",note:"安装、修复和备份进度会显示在这里。")
                } else if !store.taskHistory.isEmpty {
                    Surface(title:"本次运行") {
                        ForEach(Array(store.taskHistory.enumerated()),id:\.offset) {i,line in
                            if i>0 {Divider()}
                            Text(line).textSelection(.enabled).fixedSize(horizontal:false,vertical:true)
                        }
                    }
                }
            case .console:
                Surface(title:store.running.map{"正在运行 · "+$0} ?? "最近一次启动") {
                    if store.running != nil {Action(title:"停止游戏",symbol:"stop.fill"){stopping = true}}
                    Text(store.output.isEmpty ? "启动游戏后显示最近的日志。":store.output.joined(separator:"\n"))
                        .textSelection(.enabled).font(.system(size:12,design:.monospaced)).fixedSize(horizontal:false,vertical:true)
                }.alert("强制停止游戏？",isPresented:$stopping) {
                    Button("取消",role:.cancel){}
                    Button("停止",role:.destructive){store.stopGame()}
                } message:{Text("未保存的世界进度可能丢失。建议先从游戏菜单退出。")}
            case .help:
                DisclosureCard(title:"第一次启动游戏") {
                    Text("进入「下载 → 自动安装」，选择原版或合适的加载器。Forge 和 NeoForge 需要先准备匹配的 Java，并确认运行官方安装器。请在「设置 → Java」选择或下载运行时。")
                    Action(title:"下载游戏",symbol:"arrow.down.to.line"){store.nav.visit(.download(.game))}
                }
                DisclosureCard(title:"怎么更换实例？") {
                    Text("启动面板左下角的四格按钮打开实例列表。选用会切换启动目标，齿轮只打开设置。实例目录和存档相互独立。")
                    Action(title:"管理实例",symbol:"square.grid.2x2"){store.nav.push(.library)}
                }
                DisclosureCard(title:"如何备份或恢复世界？") {
                    Text("打开实例设置中的「存档」。退出游戏后再备份。恢复操作会生成新的存档目录，保留原来的世界。")
                }
                DisclosureCard(title:"安装失败或游戏闪退") {
                    Text("检查「任务中心」和「启动日志」。核对实例所用的 Java，并从实例概览修复游戏文件。反馈问题前请先隐去用户名、路径和服务器地址。")
                }
                Surface(title:"键盘快捷键") {
                    Setting(title:"切换主导航"){Text("⌘ 1 – 6")}
                    Setting(title:"启动当前实例"){Text("⌘ Return")}
                    Setting(title:"选择实例"){Text("⌘ O")}
                    Setting(title:"切换深浅色"){Text("⌘ ⇧ D")}
                }
            case .about:
                Surface(title:"PCL Living Fork") {
                    HStack(spacing:16) {
                        Image(nsImage:Artwork.logo).resizable().renderingMode(.template).frame(width:62,height:62)
                        VStack(alignment:.leading,spacing:5) {
                            Text("PCL Living Fork").font(.title2.weight(.semibold))
                            Text("macOS · Apple Silicon · \(Package.version)").opacity(0.75)
                        }
                    }
                    Divider()
                    Text("基于龙腾猫跃与 PCL 贡献者开发的 Plain Craft Launcher，由 DDZmumo 与 PCL Living Fork 贡献者维护。第三方修改版本，与 Mojang 或 Microsoft 无隶属关系。")
                        .fixedSize(horizontal:false,vertical:true)
                    HStack {
                        Action(title:"项目主页",symbol:"arrow.up.right") {NSWorkspace.shared.open(URL(string:"https://github.com/DDZmumo/PCL-Living-Fork")!)}
                        Action(title:"来源与许可",symbol:"doc.text") {NSWorkspace.shared.open(Package.resources.appendingPathComponent("Legal"))}
                    }
                }
            }
        }
    }
}
