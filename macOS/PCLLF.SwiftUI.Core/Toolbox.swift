// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit
import Darwin

enum ToolboxMemory {
    // Only release this application's recreatable images and unused allocator
    // pages. macOS decides how much it can reclaim without disturbing games.
    @MainActor static func releaseUnused() async -> Int {
        autoreleasepool {
            Artwork.releaseCachedImages()
            SidebarGlyph.releaseCachedImages()
            WallpaperScene.releaseCachedTextures()
        }
        return await Task.detached(priority:.utility){malloc_zone_pressure_relief(nil,0)}.value
    }
}

struct ToolboxPage:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var result:Message?
    @State private var cleaning = false
    @State private var optimizing = false
    @State private var confirmMemory = false
    private struct Luck:Decodable {let score:Int;let description:String}

    private func luck() {
        guard !store.preview else {return}
        let key = "PCLLF.Toolbox.Installation"
        let id = UserDefaults.standard.string(forKey:key) ?? UUID().uuidString
        UserDefaults.standard.set(id,forKey:key)
        Task {
            do {
                let value:Luck = try await Core.call(.luck,["id":id])
                result = Message(text:NativeText.format("你今天的人品值是 {0}",value.score)+NativeText.localized(value.description))
            } catch {store.failure = Message(text:error.localizedDescription)}
        }
    }
    private func optimize() {
        guard !store.preview,!optimizing else {return}
        optimizing = true
        Task {
            defer {optimizing = false}
            let bytes = await ToolboxMemory.releaseUnused()
            let released = ByteCountFormatter.string(fromByteCount:Int64(bytes),countStyle:.memory)
            let amount = String(format:"%.1f GiB",Preferences.availableGiB)
            result = Message(text:"已清理工作台图像缓存。内存分配器回收 \(released)，当前系统可用约 \(amount)。")
        }
    }
    private func tool(_ name:String,caution:Bool = false,_ action:@escaping ()->Void) -> some View {
        Button(action:action) {
            Text(NativeText.localized(name)).font(.system(size:14)).lineLimit(1).minimumScaleFactor(0.85)
                .foregroundStyle(caution ? Color.orange:style.ink)
                .frame(maxWidth:.infinity,minHeight:36)
                .background(style.ink.opacity(0.08),in:RoundedRectangle(cornerRadius:8))
                .overlay(RoundedRectangle(cornerRadius:8).strokeBorder(style.border))
        }.buttonStyle(Feedback())
    }
    var body:some View {
        StackPage {
            VStack(alignment:.leading,spacing:16) {
                VStack(alignment:.leading,spacing:12) {
                    Text("工具百宝箱").font(.system(size:15,weight:.semibold))
                    HStack(spacing:15) {
                        tool("今日人品"){luck()}.help("同一天、同一台设备的结果保持一致。")
                        tool(optimizing ? "整理中…":"内存优化"){confirmMemory = true}
                            .disabled(optimizing || store.preview)
                            .help("释放此工作台中可重建的缓存与空闲内存。")
                        tool("清理游戏垃圾",caution:true){cleaning = true}
                            .disabled(store.locked || store.scanning || store.preview)
                            .help("检查已添加的游戏目录，按类别选择要移到废纸篓的文件。")
                    }
                    if let result {Text(NativeText.message(result.text)).font(.system(size:13)).textSelection(.enabled)}
                }.padding(20).frosted(radius:14)
                ToolboxDownload()
            }
        }
        .sheet(isPresented:$cleaning){ToolboxCleanup().environmentObject(store)}
        .alert("释放工作台的空闲内存？",isPresented:$confirmMemory) {
            Button("取消",role:.cancel){}
            Button("整理内存",action:optimize)
        } message:{
            Text("物理内存 \(ByteCountFormatter.string(fromByteCount:Int64(ProcessInfo.processInfo.physicalMemory),countStyle:.memory))，当前可用约 \(String(format:"%.1f",Preferences.availableGiB)) GiB。\n将清理图像和壁纸缓存，交由 macOS 回收空闲内存。不会终止其他进程。")
        }
    }
}
