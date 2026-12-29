// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit
import UniformTypeIdentifiers

struct OptiFabricChoice:Decodable,Identifiable {
    let id,version,file,digest:String
    var local:String? = nil
    var installed:Bool {id == "installed"}
    var request:Parameters {
        var result:Parameters = ["id":id,"digest":digest]
        result["file"] = local
        return result
    }
    func attach(to input:inout Parameters) {
        if installed {input["keepBridge"] = true}
        else {
            input["optiFabric"] = request
            if local == nil {input["source"] = "curseforge"}
        }
    }
}

struct OptiFabricCard:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Binding var choice:VersionOptions
    @Binding var accepted:Bool
    @State private var expanded = false
    @State private var request:UUID?
    @State private var local:URL?
    @State private var versions:[OptiFabricChoice]?
    @State private var error:String?
    private struct Response:Decodable {let versions:[OptiFabricChoice]}

    private func select(_ item:OptiFabricChoice?) {
        accepted = false
        choice.bridge = item
        choice.chooseOptiFine(nil)
        expanded = false
    }
    private func chooseLocal() {
        let panel = NSOpenPanel()
        panel.title = NativeText.localized("选择 OptiFabric 模组")
        if let type = UTType(filenameExtension:"jar") {panel.allowedContentTypes = [type]}
        panel.resolvesAliases = false
        guard panel.runModal() == .OK,let url = panel.url else {return}
        local = url.standardizedFileURL
        request = UUID()
    }

    var body:some View {
        DownloadGroup(title:"OptiFabric",expanded:$expanded,badge:choice.bridge?.version ?? "搭配 OptiFine",
                      clear:choice.bridge == nil ? nil:{select(nil)}) {
            VStack(alignment:.leading,spacing:9) {
                Text("在 Fabric 上使用 OptiFine 时，先选择可信的 OptiFabric，再选择对应的 OptiFine。模组声明不能保证所有组合都能运行。")
                    .font(.callout).opacity(0.84).fixedSize(horizontal:false,vertical:true)
                HStack {
                    Action(title:"从本地选择",symbol:"folder",run:chooseLocal)
                    Action(title:"从 CurseForge 获取",symbol:"arrow.down.to.line") {
                        local = nil
                        request = UUID()
                    }
                    if request != nil {ProgressView().controlSize(.small)}
                }.disabled(store.preview || request != nil)
                if let error {
                    Label(error,systemImage:"exclamationmark.circle")
                        .fixedSize(horizontal:false,vertical:true).textSelection(.enabled)
                }
                if let versions {
                    if versions.isEmpty {Text("没有找到匹配的 OptiFabric 版本。").opacity(0.78)}
                    else {
                        ScrollView {
                            LazyVStack(spacing:0) {
                                ForEach(versions) {item in
                                    DownloadBand(selected:choice.bridge?.digest == item.digest,select:{select(item)}) {
                                        BlockIcon(asset:"Fabric",size:32)
                                        DownloadCaption(title:item.version,info:item.file)
                                        if choice.bridge?.digest == item.digest {Image(systemName:"checkmark")}
                                    }
                                }
                            }
                        }.frame(height:min(300,CGFloat(versions.count)*52))
                    }
                }
            }
        }
        .task(id:request) {
            guard let request,!store.preview else {return}
            defer {if self.request == request {self.request = nil}}
            error = nil
            versions = nil
            let path = local
            var input:Parameters = ["id":choice.game,"loader":"optifabric","loaderVersion":choice.version]
            if let path {input["file"] = path.path}
            else {input["project"] = "cf:322385"}
            do {
                let response:Response = try await Core.call(.loaders,input)
                try Task.checkCancellation()
                var options = response.versions
                if let path,options.count == 1 {options[0].local = path.path}
                versions = options
            } catch where Task.isCancelled {return}
            catch {self.error = error.localizedDescription}
        }
    }
}
