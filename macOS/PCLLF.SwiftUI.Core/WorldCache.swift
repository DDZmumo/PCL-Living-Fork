// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import Darwin

enum WorldCache:String,CaseIterable,Identifiable {
    case terrain="Generated",surfaces="Cache",support="Runtime"
    var id:String {rawValue}
    var title:String {
        switch self {
        case .terrain:return "原版生成区块"
        case .surfaces:return "存档地表图层"
        case .support:return "官方支持文件"
        }
    }

    // Enumerate only the host's own named layouts. Never recurse through a
    // directory entry from a world, a mount change, or a symbolic link.
    func scan(_ storage:URL) throws -> CachePlan {
        var record=stat()
        guard storage.isFileURL,lstat(storage.path,&record)==0,record.st_mode & S_IFMT == S_IFDIR else {
            throw WorkbenchError("工作台目录不可用。")
        }
        let device=record.st_dev
        func contents(_ folder:URL)throws->[URL] {
            try Task.checkCancellation()
            var info=stat()
            guard lstat(folder.path,&info)==0,info.st_mode & S_IFMT == S_IFDIR,info.st_dev==device,
                  LaunchCommand.absolutePath(folder.resolvingSymlinksInPath())==LaunchCommand.absolutePath(folder) else {return []}
            return try FileManager.default.contentsOfDirectory(at:folder,includingPropertiesForKeys:nil,options:.skipsHiddenFiles)
        }
        func digest(_ url:URL,length:Int)->Bool {
            let name=url.lastPathComponent
            return name.utf8.count==length && name.allSatisfy(\.isHexDigit)
        }
        func coordinates(_ file:URL,_ prefix:String,_ ext:String?=nil)->(Int,Int)? {
            let name=file.lastPathComponent
            let parts=name.split(separator:".",omittingEmptySubsequences:false)
            guard parts.count==(ext==nil ? 3:4),parts[0]==prefix,
                  let x=Int(parts[1]),let z=Int(parts[2]),(-1_875_000...1_875_000).contains(x),
                  (-1_875_000...1_875_000).contains(z),
                  name=="\(prefix).\(x).\(z)"+(ext.map{"."+$0} ?? "") else {return nil}
            return (x,z)
        }
        var entries:[CachePlan.Entry]=[]
        func include(_ file:URL)throws {
            try Task.checkCancellation()
            guard let entry=CachePlan.Entry(file),entry.device==device else {return}
            entries.append(entry)
        }
        let base=storage.appendingPathComponent("WorldExplorer").appendingPathComponent(rawValue)
        for folder in try contents(base) {
            if self == .support {
                if digest(folder,length:40) {try include(folder)}
                continue
            }
            guard digest(folder,length:64) else {continue}
            for dimension in try contents(folder) where ["0","1","-1"].contains(dimension.lastPathComponent) {
                for region in try contents(dimension) {
                    if self == .surfaces {
                        if coordinates(region,"r","tilecache") != nil {try include(region)}
                        continue
                    }
                    guard let (rx,rz)=coordinates(region,"r") else {continue}
                    for file in try contents(region) {
                        guard let (x,z)=coordinates(file,"c","nbtz"),x>>5==rx,z>>5==rz else {continue}
                        try include(file)
                    }
                }
            }
        }
        return CachePlan(explorer:entries)
    }
}

private extension CachePlan {
    init(explorer:[Entry]) {entries=explorer}
}

struct WorldCacheButton:View {
    let storage:URL
    @State private var open=false
    @State private var plans:[WorldCache:CachePlan]=[:]
    @State private var categories:Set<WorldCache>=[.terrain,.surfaces]
    @State private var working=false
    @State private var message:String?
    @State private var pending:CachePlan?
    private var chosen:CachePlan {
        CachePlan(explorer:WorldCache.allCases.filter(categories.contains).flatMap {plans[$0]?.entries ?? []})
    }
    private func bytes(_ value:Int64)->String {ByteCountFormatter.string(fromByteCount:value,countStyle:.file)}
    var body:some View {
        IconAction(symbol:"internaldrive",help:"管理地图缓存"){open=true}
            .popover(isPresented:$open) {
                VStack(alignment:.leading,spacing:12) {
                    Text("管理地图缓存").font(.headline)
                    Text("包含所有种子与存档的预览缓存。移除后可重新生成，保留存档与地图标记。")
                        .font(.caption).fixedSize(horizontal:false,vertical:true)
                    ForEach(WorldCache.allCases) {kind in
                        HStack {
                            Toggle(kind.title,isOn:Binding(get:{categories.contains(kind)},set:{enabled in
                                if enabled {categories.insert(kind)} else {categories.remove(kind)}
                            }))
                            Spacer()
                            Text(bytes(plans[kind]?.size ?? 0)).monospacedDigit()
                        }.disabled(working || plans[kind]?.entries.isEmpty != false)
                    }
                    if categories.contains(.support) {
                        Text("移除支持文件后，缺少的库或映射需要重新下载。").font(.caption).foregroundStyle(.orange)
                    }
                    if let message {Text(message).font(.callout).fixedSize(horizontal:false,vertical:true)}
                    HStack {
                        if working {ProgressView().controlSize(.small)}
                        Spacer()
                        Action(title:"关闭"){open=false}.disabled(working)
                        Action(title:"清理所选缓存"){pending=chosen}.disabled(working || chosen.entries.isEmpty)
                    }
                }.frame(width:304).padding(16)
                    .task {await scan()}
                    .alert(item:$pending) {plan in
                        Alert(title:Text("移到废纸篓？"),message:Text("将移除 \(plan.entries.count) 个地图缓存文件，共 \(bytes(plan.size))。"),
                              primaryButton:.destructive(Text("移除")){remove(plan)},secondaryButton:.cancel(Text("取消")))
                    }
            }
    }
    private func scan() async {
        working=true
        plans=[:]
        defer {working=false}
        let location=storage
        do {
            plans=try await Task.detached(priority:.utility) {
                try Dictionary(uniqueKeysWithValues:WorldCache.allCases.map{($0,try $0.scan(location))})
            }.value
        } catch {message=error.localizedDescription}
    }
    private func remove(_ plan:CachePlan) {
        working=true
        Task {
            do {
                try await Task.detached(priority:.utility) {
                    try plan.clear {try FileManager.default.trashItem(at:$0,resultingItemURL:nil)}
                }.value
                message="所选缓存已移到废纸篓。"
            } catch {message=error.localizedDescription}
            await scan()
        }
    }
}
