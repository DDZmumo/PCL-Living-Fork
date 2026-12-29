// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

extension Preferences {
    mutating func relocatePreferences(_ old:String,to new:String,source:URL,target:URL,folder:LibraryFolder) {
        let previous = directoryKey(source)
        let key = instanceKey(old,in:source)
        let future = (folder.volume ?? "")+target.path
        let next = future+"/"+new
        guard key != next else {return}
        if previous != future {
            var locations = libraryFolders ?? []
            for location in [LibraryFolder(path:gameRoot,volume:gameVolume),folder] where !locations.contains(where:{$0.id == location.id}) {
                locations.append(location)
            }
            libraryFolders = locations
            gameRoot = folder.path
            gameVolume = folder.volume
            if selected[previous] == old {selected[previous] = nil}
            selected[future] = new
        } else if selected[previous] == old {selected[previous] = new}
        overrides[next] = overrides.removeValue(forKey:key)
        favorites = Set(favorites.map{path in
            if path == key {return next}
            if path.hasPrefix(key+"/") {return next+String(path.dropFirst(key.count))}
            return path
        })
    }
}

struct RelocationPlan:Decodable {
    let id,source,target,proof:String
    let moving:Bool
    let files,libraries:Int
    let size:Int64
}
private struct RelocationDecision:Identifiable {
    let plan:RelocationPlan
    let request:Parameters
    let location:LibraryFolder
    let directory:URL
    let revision:InstanceRevision
    var id:String {plan.proof}
    var message:String {
        let paths = plan.source+"\n→ "+plan.target
        if !plan.moving {
            return paths+NativeText.localized("\n\n会同步重命名版本清单、客户端和还原记录。已导出的启动脚本需重新生成。")
        }
        let size = ByteCountFormatter.string(fromByteCount:plan.size,countStyle:.file)
        let paragraphs = [
            NativeText.format("\n\n将校验 {0} 个实例文件与 {1} 个支持文件，共 {2}。",plan.files,plan.libraries,size),
            NativeText.localized("原版本保存在源目录的 .workbench/.relocation-backups 中，已生成的还原记录将移到新位置。"),
            NativeText.localized("完成后切换游戏目录。版本独立的高级启动设置需在新目录重新确认。")
        ]
        return paths+paragraphs.joined(separator:NativeText.active == "en" ? " ":"")
    }
}

private struct RelocatedVersion:Decodable {let id:String;let retained:String?}

struct InstanceRelocation:View {
    @EnvironmentObject private var store:WorkbenchStore
    let scope:InstanceRevision
    let moving:Bool
    @State private var name = ""
    @State private var naming = false
    @State private var pending:RelocationDecision?
    private func chooseTarget() {
        guard scope.canWrite(store),!scope.shared else {return}
        let picker = NSOpenPanel()
        picker.title = NativeText.localized("移动到另一个游戏文件夹")
        picker.message = NativeText.localized("请选择已有的 Minecraft 文件夹，或为此版本新建一个空文件夹。不会覆盖同名文件。")
        picker.canChooseDirectories = true
        picker.canChooseFiles = false
        picker.canCreateDirectories = true
        picker.showsHiddenFiles = true
        guard picker.runModal() == .OK,let url = picker.url,scope.canWrite(store) else {return}
        do {
            let isDefault = LaunchCommand.absolutePath(url) == LaunchCommand.absolutePath(store.storage.defaultRoot)
            let volume = try url.resourceValues(forKeys:[.volumeUUIDStringKey]).volumeUUIDString
            let selected = LibraryFolder(path:isDefault ? "":url.path,volume:isDefault ? nil:volume)
            let directory = try selected.url(in:store.storage)
            try ProfileStorage.validateGameDirectory(directory)
            try preview(name:scope.id,folder:selected,directory:directory)
        } catch {store.failure = Message(text:error.localizedDescription)}
    }
    private func preview(name:String,folder:LibraryFolder,directory:URL) throws {
        guard scope.canWrite(store) else {return}
        let proposed = (folder.volume ?? "")+directory.path+"/"+name
        guard proposed != store.key(scope.id),store.settings.overrides[proposed] == nil else {
            throw WorkbenchError("目标与当前版本相同，或已有同名版本的独立设置。请更换名称或目录。")
        }
        var request = scope.input
        request["name"] = name
        request["action"] = "preview"
        if moving {request["destination"] = try ResourceExport.destination(directory)}
        store.perform(moving ? "检查迁移目标":"检查新版本名称") {report in
            let plan:RelocationPlan = try await Core.call(.relocateInstance,request,report:report)
            guard scope.current(in:store),plan.id == name,plan.moving == moving else {
                throw WorkbenchError("所选版本或目标目录已变化。")
            }
            pending = RelocationDecision(plan:plan,request:request,location:folder,directory:directory,revision:scope)
            return "检查完成，请确认目标位置"
        }
    }
    private func commit(_ target:RelocationDecision) {
        guard target.revision.canWrite(store),target.revision == scope else {return}
        let previous = store.root
        let id = scope.id
        let old = store.folder(id)
        var request = target.request
        request["action"] = "apply"
        request["proof"] = target.plan.proof
        request["approved"] = true
        store.perform(moving ? "迁移实例":"重命名版本") {report in
            let result:RelocatedVersion = try await Core.call(.relocateInstance,request,report:report)
            var settings = store.settings
            let sourceVolume = settings.gameVolume
            settings.relocatePreferences(id,to:result.id,source:previous,target:target.directory,folder:target.location)
            store.settings = settings
            if let run = store.lastRun,run.id == id,run.volume == sourceVolume,
               LaunchCommand.absolutePath(run.folder) == LaunchCommand.absolutePath(old) {
                let updated = GameRunRecord(id:result.id,folder:store.folder(result.id),version:run.version,started:run.started,
                    ended:run.ended,code:run.code,manuallyStopped:run.manuallyStopped,crashed:run.crashed,
                    reachedWindow:run.reachedWindow,interrupted:run.interrupted,volume:settings.gameVolume,shared:run.shared)
                store.lastRun = updated
                do {try store.storage.saveRun(updated)}
                catch {store.failure = Message(text:"已移动版本，但无法更新上次运行记录。")}
            }
            store.nav.visit(.library)
            store.refresh()
            if let path = result.retained {
                let backup = URL(fileURLWithPath:path,isDirectory:true)
                if path.hasPrefix(LaunchCommand.absolutePath(previous)+"/.workbench/.relocation-backups/"),
                   LaunchCommand.absolutePath(backup.resolvingSymlinksInPath()) == path {
                    NSWorkspace.shared.activateFileViewerSelecting([backup])
                }
            }
            return moving ? "已迁移 \(result.id)，已在访达中定位原版本副本":"版本已重命名为 \(result.id)"
        }
    }
    var body:some View {
        Action(title:moving ? "移动…":"重命名") {
            if moving {chooseTarget()}
            else {name = scope.id;naming = true}
        }.disabled(!scope.canWrite(store) || moving && scope.shared)
            .alert("重命名版本",isPresented:$naming) {
                TextField("版本名称",text:$name)
                Button("取消",role:.cancel){}
                Button("检查名称") {
                    do {
                        try preview(name:name.trimmingCharacters(in:.whitespacesAndNewlines),
                                    folder:store.selectedLibraryFolder,directory:store.root)
                    } catch {store.failure = Message(text:error.localizedDescription)}
                }.disabled(name.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty || name == scope.id)
            } message:{Text("将重命名磁盘上的版本文件夹。名称不能与其他版本重复。")}
            .alert(NativeText.localized(moving ? "移动实例并切换目录？":"确认重命名？"),
                   isPresented:Binding(get:{pending != nil},set:{if !$0 {pending = nil}}),presenting:pending) {target in
                Button("取消",role:.cancel){}
                Button(NativeText.localized(moving ? "确认移动":"重命名")){commit(target)}
            } message:{target in Text(verbatim:target.message)}
    }
}
