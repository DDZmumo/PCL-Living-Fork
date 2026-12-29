// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct OptiFineChoice:Identifiable,Decodable {
    let file,version,date:String
    let preview,compatible:Bool
    let forge,neoForge:String?
    var id:String {file}
    var description:String {
        var values = [preview ? "预览版":"正式版",date]
        if let forge,!forge.isEmpty {values.append("Forge "+forge)}
        if let neoForge,!neoForge.isEmpty {values.append("NeoForge "+neoForge)}
        return values.joined(separator:" · ")
    }
}

private struct OptiFineList:Decodable {let versions:[OptiFineChoice]}

struct OptiFineCard:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Binding var choice:VersionOptions
    @Binding var accepted:Bool
    @State private var options:[OptiFineChoice]?
    @State private var error:String?
    @State private var revision = 0
    @State private var expanded = false
    private var locked:Bool {choice.loader == .fabric && choice.bridge == nil || options?.isEmpty == true && choice.optiFine == nil}
    private var status:String {
        if choice.loader == .fabric && choice.bridge == nil {return "请先选择 OptiFabric"}
        if let value = choice.optiFine {return "HD U "+value.version}
        if error != nil {return "加载失败"}
        guard let options else {return store.preview ? "按官方兼容清单选择":"获取中……"}
        if options.isEmpty {return "暂无已校验版本"}
        if !options.contains(where:\.compatible) {return "请更换加载器版本"}
        return "可以添加"
    }
    private func choose(_ value:OptiFineChoice?) {
        accepted = false
        choice.chooseOptiFine(value)
        expanded = false
    }
    var body:some View {
        DownloadGroup(title:"OptiFine",expanded:$expanded,badge:status,locked:locked,
                      clear:choice.optiFine == nil ? nil:{choose(nil)}) {
            if let options {
                Text("仅列出具有可信校验值的官方版本。更改加载器后请重新选择。")
                    .font(.system(size:12)).opacity(0.8).fixedSize(horizontal:false,vertical:true)
                    .frame(maxWidth:.infinity,alignment:.leading).padding(.bottom,6)
                ScrollView {
                    LazyVStack(spacing:0) {
                        ForEach(options) {item in
                            HStack(spacing:4) {
                                DownloadBand(select:{choose(item)}) {
                                    BlockIcon(asset:"Grass",size:32)
                                    DownloadCaption(title:"HD U "+item.version,info:item.description)
                                    if choice.optiFine?.file == item.file {Image(systemName:"checkmark")}
                                    if !item.compatible {Text("不兼容").font(.callout)}
                                }.disabled(!item.compatible).help(item.description)
                                ComponentDownloadActions(component:.init(game:choice.game,kind:"optifine",version:item.file))
                            }
                        }
                    }
                }.frame(height:min(440,CGFloat(options.count*52)))
            } else {
                DownloadStatus(message:"正在读取 OptiFine 官方版本列表",error:error){revision += 1}
            }
        }.disabled(locked).opacity(locked ? 0.55:1)
        .task(id:revision) {
            guard !store.preview,choice.loader != .fabric || choice.bridge != nil else {return}
            error = nil
            do {
                let result:OptiFineList = try await Core.call(.loaders,[
                    "id":choice.game,"loader":"optifine","targetLoader":choice.loader.key,"targetVersion":choice.version,
                    "withOptiFabric":choice.bridge != nil])
                try Task.checkCancellation()
                options = result.versions
                if result.versions.isEmpty {expanded = false}
            } catch where Task.isCancelled {return}
            catch {self.error = error.localizedDescription}
        }
    }
}
