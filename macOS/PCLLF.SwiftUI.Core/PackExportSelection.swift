// SPDX-License-Identifier: MPL-2.0
import AppKit
import ImageIO
import SwiftUI

struct PackExportInventory:Decodable {
    struct File:Decodable,Identifiable {
        let id:Int
        let path,group:String
        let bytes:Int64
    }
    let signature,name,version,minecraft,loader:String
    let optiFine:String?
    let omitted:Int
    let files:[File]
    static let standard:Set<String> = ["options","mods","content","config","resourcepacks","shaders","shaderOptions","licenses"]
    static let personal:Set<String> = ["servers","personal","maps","screenshots","schematics","saves","replays"]
    static let groups = [
        ("options","游戏设置"),("mods","Mod"),("disabled","已禁用的 Mod"),("content","脚本、数据包及整合包内容"),
        ("config","Mod 设置"),("resourcepacks","资源包"),("shaders","光影包"),("shaderOptions","光影包设置"),
        ("licenses","协议"),("personal","快捷栏、命令历史与模组个人记录"),("maps","已绘制的地图与路标"),
        ("screenshots","截图"),("schematics","投影与结构"),("replays","录像回放"),("saves","单人游戏存档"),("servers","服务器列表")
    ]
    var defaults:Set<Int> {Set(files.filter{Self.standard.contains($0.group)}.map(\.id))}
}

struct PackExportReview:Decodable,Identifiable {
    let proof:String
    let count,references,bundled:Int
    let bytes:Int64
    let assets:[String]
    var id:String {proof}
}

enum PackFormat:String,CaseIterable,Codable {
    case modrinth,mmc,mcbbs,curseforge
    var title:String {
        switch self {
        case .modrinth:return "Modrinth"
        case .mmc:return "MultiMC / Prism"
        case .mcbbs:return "MCBBS"
        case .curseforge:return "CurseForge"
        }
    }
    var suffix:String {self == .modrinth ? "mrpack":"zip"}
    var supportsReferences:Bool {self == .modrinth || self == .curseforge}
}

struct PackExportSettings:Codable {
    var title,version:String
    var author = ""
    var summary = ""
    var format = PackFormat.modrinth
    // Exported settings never include file paths, authentication, a Java path,
    // private selections, or permission to send hashes to an online service.
    var groups = PackExportInventory.standard

    var valid:Bool {
        [title,version].allSatisfy{!$0.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty}
            && [title,version,author].allSatisfy{$0.utf16.count <= 200}
            && summary.utf16.count <= 1000
            && [title,version,author,summary].allSatisfy{$0.rangeOfCharacter(from:.controlCharacters) == nil}
    }

    static func image(_ url:URL)throws->Data {
        let file = try url.resourceValues(forKeys:[.fileSizeKey,.isRegularFileKey,.isSymbolicLinkKey])
        guard file.isRegularFile == true,file.isSymbolicLink != true,(file.fileSize ?? Int.max) <= 20*1024*1024,
              let source = CGImageSourceCreateWithURL(url as CFURL,nil) else {throw WorkbenchError("请选择不超过 20 MiB 的本地图像。")}
        let options:[CFString:Any] = [kCGImageSourceCreateThumbnailFromImageAlways:true,
                                    kCGImageSourceCreateThumbnailWithTransform:true,kCGImageSourceThumbnailMaxPixelSize:256]
        guard let cg = CGImageSourceCreateThumbnailAtIndex(source,0,options as CFDictionary),
              let data = NSBitmapImageRep(cgImage:cg).representation(using:.png,properties:[:]),data.count <= 524288
        else {throw WorkbenchError("无法读取此图片，请选用其他图标。")}
        return data
    }
}

struct PackExportFilesView:View {
    @Environment(\.workbench) private var style
    let inventory:PackExportInventory
    @Binding var selection:Set<Int>
    @State private var expanded = Set<String>()
    @State private var query = ""
    private var total:Int64 {inventory.files.reduce(0){$0 + (selection.contains($1.id) ? $1.bytes:0)}}
    private func size(_ bytes:Int64)->String {bytes == 0 ? "0 KB":ByteCountFormatter.string(fromByteCount:bytes,countStyle:.file)}

    var body:some View {
        VStack(alignment:.leading,spacing:8) {
            HStack {
                Text(NativeText.format("{0} / {1} 个文件 · ",selection.count,inventory.files.count)+size(total)).font(.callout).lineLimit(1)
                Spacer()
                Action(title:"默认选择"){selection = inventory.defaults}
                Action(title:"清空"){selection.removeAll()}
            }
            if inventory.files.isEmpty {
                Text("没有可选的资源文件，将仅导出游戏与加载器信息。").font(.callout)
            } else {
                DownloadSearch(text:$query,placeholder:"搜索导出文件",live:true,search:{})
                let visible = inventory.files.filter{query.isEmpty || $0.path.localizedCaseInsensitiveContains(query)}
                let grouped = Dictionary(grouping:visible,by:\.group)
                ForEach(PackExportInventory.groups,id:\.0) {group in
                    if let files = grouped[group.0] {category(group.0,group.1,files)}
                }
                if visible.isEmpty {Text("没有匹配的文件。").font(.callout).padding(.vertical,8)}
            }
            Text("跳过了 \(inventory.omitted) 个链接、私密文件或不支持的项目。游戏本体、依赖库、启动器和账号数据不会打入整合包。")
                .font(.caption).opacity(0.8).fixedSize(horizontal:false,vertical:true)
        }
    }

    private func category(_ key:String,_ title:String,_ files:[PackExportInventory.File])->some View {
        let ids = Set(files.map(\.id))
        let count = selection.intersection(ids).count
        let all = count == ids.count
        let open = expanded.contains(key) || !query.isEmpty
        return VStack(alignment:.leading,spacing:6) {
            HStack(spacing:8) {
                Button {
                    if all {selection.subtract(ids)} else {selection.formUnion(ids)}
                } label:{
                    Image(systemName:all ? "checkmark.square.fill":count>0 ? "minus.square.fill":"square")
                        .font(.system(size:16)).frame(width:24,height:32)
                }.buttonStyle(Feedback()).accessibilityLabel((all ? "取消选择":"选择")+title)
                    .accessibilityValue("已选 \(count) / \(files.count)")
                Button {
                    withAnimation(style.spring) {if !expanded.insert(key).inserted {expanded.remove(key)}}
                } label:{
                    HStack(spacing:7) {
                        Text(title).fontWeight(.medium)
                        if PackExportInventory.personal.contains(key) {InstanceChip(title:"个人数据")}
                        Spacer(minLength:0)
                        Text("\(count) / \(files.count)").monospacedDigit().opacity(0.78)
                        Image(systemName:"chevron.down").rotationEffect(.degrees(open ? 180:0))
                    }.frame(minHeight:34).contentShape(Rectangle())
                }.buttonStyle(Feedback()).disabled(!query.isEmpty)
            }
            if open {
                ScrollView {
                    LazyVStack(alignment:.leading,spacing:5) {
                        ForEach(files) {file in
                            HStack {
                                Toggle(file.path,isOn:Binding(get:{selection.contains(file.id)},set:{value in
                                    if value {selection.insert(file.id)} else {selection.remove(file.id)}
                                })).toggleStyle(WorkbenchCheckBox()).lineLimit(1).truncationMode(.middle).help(file.path)
                                Spacer()
                                Text(size(file.bytes)).font(.caption).opacity(0.74)
                            }.frame(minHeight:25)
                        }
                    }.padding(.horizontal,4)
                }.frame(height:min(230,CGFloat(files.count)*30)).padding(.leading,25)
                    .transition(style.motion ? .opacity.combined(with:.offset(y:-5)):.identity)
            }
        }.padding(.horizontal,7).background(open ? style.selection.opacity(0.5):Color.clear,in:RoundedRectangle(cornerRadius:8))
    }
}
