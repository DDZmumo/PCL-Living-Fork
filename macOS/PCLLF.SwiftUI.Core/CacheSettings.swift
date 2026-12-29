// SPDX-License-Identifier: MPL-2.0
import AppKit
import Darwin
import SwiftUI

struct CacheLocation:Codable,Equatable {
    let path:String
    let volume:String?
    let inode:UInt64
    static func make(in directory:URL)throws ->Self {
        let files=FileManager.default
        guard directory.isFileURL else {throw WorkbenchError("缓存需要本地目录。")}
        let parent=directory.resolvingSymlinksInPath()
        let child=parent.appendingPathComponent("PCLLF Cache",isDirectory:true)
        if !files.fileExists(atPath:child.path) {
            try files.createDirectory(at:child,withIntermediateDirectories:false,attributes:[.posixPermissions:0o700])
        }
        var info=stat()
        guard lstat(child.path,&info)==0,info.st_mode & S_IFMT == S_IFDIR,files.isWritableFile(atPath:child.path),
              !child.path.contains(":"),child.path==child.resolvingSymlinksInPath().path else {
            throw WorkbenchError("缓存位置必须为可写的本地文件夹。")
        }
        return Self(path:child.path,volume:try child.resourceValues(forKeys:[.volumeUUIDStringKey]).volumeUUIDString,
                    inode:info.st_ino)
    }
    func resolved()throws ->URL {
        let folder=URL(fileURLWithPath:path,isDirectory:true)
        var info=stat()
        guard path.hasPrefix("/"), folder.lastPathComponent=="PCLLF Cache",
              lstat(path,&info)==0,info.st_mode & S_IFMT == S_IFDIR,info.st_ino==inode,
              folder.resolvingSymlinksInPath().path==path,
              try folder.resourceValues(forKeys:[.volumeUUIDStringKey]).volumeUUIDString==volume
        else {throw WorkbenchError("缓存磁盘已断开或目录已移动，请重新选择。")}
        return folder
    }
}

extension WorkbenchStore {
    func cacheRoot()throws ->URL {
        if let config=settings.cache {return try config.resolved()}
        return storage.directory.resolvingSymlinksInPath()
    }
}

struct CachePlan:Identifiable {
    let id=UUID()
    struct Entry:Equatable {
        let url:URL
        let device:dev_t
        let inode:ino_t
        let size:Int64
        let modified:Int
        init?(_ path:URL) {
            var info=stat()
            guard lstat(path.path,&info)==0,info.st_mode & S_IFMT == S_IFREG,info.st_nlink==1,
                  LaunchCommand.absolutePath(path.resolvingSymlinksInPath())==LaunchCommand.absolutePath(path)
            else {return nil}
            url=path
            size=info.st_size
            inode=info.st_ino
            device=info.st_dev
            modified=info.st_mtimespec.tv_sec &* 1_000_000_000 &+ info.st_mtimespec.tv_nsec
        }
    }
    let entries:[Entry]
    var size:Int64 {entries.reduce(0){$0+$1.size}}
    init(root:URL)throws {
        var valid:[Entry]=[]
        for (dir,suffix) in [("PageCache","xml"),("DescriptionTranslations","json")] {
            let folder=root.appendingPathComponent(dir,isDirectory:true)
            guard FileManager.default.fileExists(atPath:folder.path) else {continue}
            guard LaunchCommand.absolutePath(folder.resolvingSymlinksInPath())==LaunchCommand.absolutePath(folder)
            else {throw WorkbenchError("缓存文件夹已被链接替换。")}
            for file in try FileManager.default.contentsOfDirectory(at:folder,includingPropertiesForKeys:nil,options:.skipsHiddenFiles) {
                let name=file.deletingPathExtension().lastPathComponent
                guard name.count==64,name.allSatisfy(\.isHexDigit),file.pathExtension==suffix,let entry=Entry(file) else {continue}
                valid.append(entry)
            }
        }
        entries=valid
    }
    func clear(using discard:(URL)throws->Void)throws {
        for item in entries where Entry(item.url) != item {throw WorkbenchError("缓存已变化，请重新扫描。")}
        for item in entries {
            guard Entry(item.url)==item else {throw WorkbenchError("文件已被替换，已停止清理。")}
            try discard(item.url)
        }
    }
}

struct CacheSettings:View {
    @EnvironmentObject private var store:WorkbenchStore
    @State private var pending:CachePlan?
    @State private var scanning=false
    var body:some View {
        SettingsRow(title:"缓存文件夹",note:store.settings.cache.map{NSString(string:$0.path).abbreviatingWithTildeInPath} ??
            "主页与简介翻译保存在工作台数据目录。新位置立即生效，保留原缓存。") {
            HStack(spacing:4) {
                IconAction(symbol:"folder",help:"打开缓存位置"){
                    do {NSWorkspace.shared.open(try store.cacheRoot())} catch {store.failure=Message(text:error.localizedDescription)}
                }
                Action(title:"选择…"){choose()}
                if store.settings.cache != nil {
                    IconAction(symbol:"arrow.uturn.backward",help:"使用默认缓存"){store.settings.cache=nil}
                }
                Action(title:"清理缓存",tone:.caution){scan()}
            }.disabled(scanning || store.locked || store.preview)
        }.alert(item:$pending) {plan in
            Alert(title:Text("将 \(plan.entries.count) 个缓存文件移到废纸篓？"),
                message:Text(NativeText.format("仅清理主页与简介翻译（{0}）。游戏文件、存档、登录信息和历史记录不受影响。",ByteCountFormatter.string(fromByteCount:plan.size,countStyle:.file))),
                primaryButton:.destructive(Text("清理")){clear(plan)},secondaryButton:.cancel(Text("取消")))
        }
    }
    private func choose() {
        let dialog=NSOpenPanel()
        dialog.canChooseFiles=false;dialog.canChooseDirectories=true;dialog.canCreateDirectories=true
        dialog.prompt=NativeText.localized("存放缓存")
        guard dialog.runModal() == .OK,let url=dialog.url else {return}
        do {store.settings.cache=try CacheLocation.make(in:url)}
        catch {store.failure=Message(text:error.localizedDescription)}
    }
    private func scan() {
        scanning=true
        Task {
            defer {scanning=false}
            do {
                let root=try store.cacheRoot()
                let plan=try await Task.detached(priority:.utility) {try CachePlan(root:root)}.value
                if plan.entries.isEmpty {store.show("没有可清理的缓存。")} else {pending=plan}
            } catch {store.failure=Message(text:error.localizedDescription)}
        }
    }
    private func clear(_ plan:CachePlan) {
        store.perform("清理缓存",cancellable:false){_ in
            try await Task.detached(priority:.utility){
                try plan.clear{url in try FileManager.default.trashItem(at:url,resultingItemURL:nil)}
            }.value
            return "已清理 \(plan.entries.count) 个缓存文件"
        }
    }
}
