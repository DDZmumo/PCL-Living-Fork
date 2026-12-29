// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import UniformTypeIdentifiers
import Darwin

extension ManagedResources {
    private var types:[UTType] {
        switch pane {
        case .screenshots:return [.png,.jpeg,.bmp]
        case .schematics:return ["litematic","schem","schematic","nbt"].compactMap{UTType(filenameExtension:$0)}
        case .mods:return ["jar","disabled"].compactMap{UTType(filenameExtension:$0)}
        default:return [.zip]
        }
    }
    func chooseFiles() {
        let picker = NSOpenPanel()
        picker.allowedContentTypes = types
        picker.allowsMultipleSelection = true
        picker.title = NativeText.format("导入{0}",NativeText.localized(noun))
        guard picker.runModal() == .OK else {return}
        _ = requestImport(picker.urls.map{$0.resolvingSymlinksInPath()})
    }
    func requestImport(_ urls:[URL])->Bool {
        guard canWrite,!urls.isEmpty,urls.allSatisfy(\.isFileURL) else {return false}
        if pane == .mods || pane == .worlds {pendingImport = urls}
        else {install(urls)}
        return true
    }
    func install(_ files:[URL]) {
        guard canWrite,!files.isEmpty else {return}
        let selection = scope
        store.perform("导入"+noun) {update in
            var completed = 0
            defer {if completed > 0 {store.resourcesChanged()}}
            for (i,url) in files.enumerated() {
                try Task.checkCancellation()
                var input = selection.input
                let map = selection.pane == .worlds
                if map {
                    input["archive"] = url.path
                    input["name"] = url.deletingPathExtension().lastPathComponent
                } else {input["source"] = url.path}
                do {
                    let _:PublishedFile = try await Core.call(map ? .worldResource:.localImport,input) {title,p in
                        update(title,(Double(i)+p)/Double(files.count))
                    }
                    completed += 1
                } catch is CancellationError {throw CancellationError()}
                catch {throw WorkbenchError("已导入 \(completed) 项。\(url.lastPathComponent) · "+error.localizedDescription)}
            }
            return "已导入 \(completed) 项到 "+selection.id
        }
    }
    func beginRename(_ entry:ManagedEntry) {
        guard canWrite else {return}
        detail = nil
        renameText = entry.id
        renaming = entry
    }
    func rename(_ entry:ManagedEntry,to text:String) {
        guard canWrite else {return}
        let name = text.trimmingCharacters(in:.whitespacesAndNewlines)
        guard name != entry.id,!name.isEmpty else {return}
        var input = scope.input.merging(entry.selection){_,new in new}
        input["name"] = name
        store.perform("重命名"+noun,cancellable:false) {_ in
            let result:PublishedFile = try await Core.call(.renameResource,input)
            let before = entry.key
            let after = storageKey(result.id)
            store.settings.favorites = Set(store.settings.favorites.map {path in
                if path == before {return after}
                if entry.file.directory,path.hasPrefix(before+"/") {return after+String(path.dropFirst(before.count))}
                return path
            })
            reselect = selected
            if reselect.remove(entry.id) != nil {reselect.insert(result.id)}
            store.resourcesChanged()
            return "已重命名为 "+result.id
        }
    }
    func reveal(_ files:[ManagedEntry] = [],quickLook:Bool = false,openImage:Bool = false) {
        guard scope.current(store),!store.preview else {return}
        var input = scope.input
        if !files.isEmpty {input["files"] = files.map(\.selection)}
        if openImage {input["openImage"] = true}
        Task {
            do {
                if files.isEmpty {
                    let result:LocalPath = try await Core.call(.localFolder,input)
                    guard scope.current(store) else {return}
                    NSWorkspace.shared.open(URL(fileURLWithPath:result.path))
                } else {
                    let result:LocalSelection = try await Core.call(.localFolder,input)
                    guard scope.current(store) else {return}
                    let urls = result.paths.map{URL(fileURLWithPath:$0)}
                    if quickLook {previewURL = urls.first}
                    else if openImage,let url = urls.first,let file = files.first {
                        let stamp = file.file.stamp.split(separator:"/")
                        var info = stat()
                        guard pane == .screenshots,stamp.count == 4,
                              lstat(url.path,&info) == 0,info.st_mode & S_IFMT == S_IFREG,
                              UInt32(stamp[0]) == UInt32(bitPattern:info.st_dev),UInt64(stamp[1]) == info.st_ino,
                              LaunchCommand.absolutePath(url.resolvingSymlinksInPath()) == url.path,
                              NSWorkspace.shared.open(url) else {throw WorkbenchError("截图已发生变化，或找不到默认图片应用。")}
                    }
                    else {NSWorkspace.shared.activateFileViewerSelecting(urls)}
                }
            } catch {store.failure = Message(text:error.localizedDescription)}
        }
    }
    func trash(_ files:[ManagedEntry]) {
        guard canWrite,!files.isEmpty else {return}
        var input = scope.input
        input["files"] = files.map(\.selection)
        store.perform("移到废纸篓",cancellable:false) {_ in
            let checked:LocalSelection = try await Core.call(.localFolder,input)
            guard checked.paths.count == files.count,scope.current(store) else {throw WorkbenchError("资源列表已改变。")}
            var completed = 0
            defer {if completed > 0 {store.resourcesChanged()}}
            for (path,entry) in zip(checked.paths,files) {
                let url = URL(fileURLWithPath:path)
                var info = stat()
                let stamp = entry.file.stamp.split(separator:"/")
                guard stamp.count==4,lstat(path,&info)==0,info.st_mode & S_IFMT != S_IFLNK,
                      UInt32(stamp[0]) == UInt32(bitPattern:info.st_dev), UInt64(stamp[1]) == info.st_ino,
                      url.lastPathComponent == entry.id,url.resolvingSymlinksInPath().standardizedFileURL == url.standardizedFileURL
                else {throw WorkbenchError("文件已移动或被替换，已停止。")}
                try FileManager.default.trashItem(at:url,resultingItemURL:nil)
                store.settings.favorites.remove(entry.key)
                completed += 1
            }
            return "已将 \(completed) 项移到废纸篓"
        }
    }
    func change(_ entries:[ManagedEntry],enabled:Bool? = nil,lock:Bool? = nil) {
        guard canWrite else {return}
        let files = entries.filter {!$0.file.directory}
        guard !files.isEmpty else {return}
        var input = scope.input
        input["files"] = files.map(\.selection)
        input["enabled"] = enabled
        input["locked"] = lock
        let title = lock.map{$0 ? "锁定更新":"解除锁定"} ?? (enabled == true ? "启用":"禁用")
        store.perform(title+noun,cancellable:false) {_ in
            let result:PublishedFile = try await Core.call(lock == nil ? .setEnabled:.setResourceLock,input)
            if let lock {
                reselect = selected
                if (filter == .locked && !lock) || (filter == .updates && lock) {
                    reselect.subtract(files.map(\.id))
                }
            }
            store.resourcesChanged()
            return "已"+title+" \(result.id) 项"
        }
    }
    func favorite(_ entry:ManagedEntry) {
        var updated = store.settings
        if entry.favorite {
            updated.favorites.remove(entry.key)
            if let id = entry.match?.project.id {
                updated.projects.removeAll{$0.id == id}
                updated.resourceFolders = updated.resourceFolders?.mapValues{$0.subtracting([id])}
            }
        } else {
            updated.favorites.insert(entry.key)
            if let project = entry.match?.project,!updated.projects.contains(where:{$0.id == project.id}) {
                updated.projects.append(project)
            }
        }
        store.settings = updated
    }
    func lookup() {
        if checking {lookupTask?.cancel();return}
        if store.settings.matchLocalUpdates == true {findUpdates()} else {confirmLookup = true}
    }
    func findUpdates(quiet:Bool = false) {
        let files = all.filter{!$0.file.directory}
        guard !files.isEmpty,!store.preview,scope.current(store) else {return}
        lookupTask?.cancel()
        let token = UUID()
        generation = token
        checking = true
        lookupTask = Task {
            defer {if generation == token {checking = false}}
            do {
                var input = scope.input
                input["files"] = files.map(\.selection)
                input["useCurseForge"] = true
                input["approved"] = true
                let info:ResourceMatches = try await Core.call(.updates,input)
                guard !Task.isCancelled,scope.current(store),generation==token else {return}
                matches = Dictionary(info.items.map{($0.file,$0)},uniquingKeysWith:{a,_ in a})
                hiddenBanner = false
                if let warning = info.warning {problem = warning}
                else if !quiet {
                    problem = nil
                    store.show("匹配 \(info.items.count) 项，\(all.filter(\.updatable).count) 项可更新")
                }
            } catch where Task.isCancelled {return}
            catch {if generation==token {problem = error.localizedDescription}}
        }
    }
    func applyUpdates(_ files:[ManagedEntry]) {
        guard canWrite,!files.isEmpty else {return}
        let available = files.filter(\.updatable)
        guard !available.isEmpty else {return}
        let location = scope
        store.perform("更新 \(available.count) 个"+noun,kind:.transfer,key:"update:"+store.resourceScope(item.id)+"/"+kind,
                      scope:store.resourceScope(item.id),writesGroup:true) {report in
            var count = 0
            defer {if count > 0 {store.resourcesChanged()}}
            for (idx,entry) in available.enumerated() {
                try Task.checkCancellation()
                guard let match = entry.match,let version = match.revision else {continue}
                var input = store.withProtection(location.input,for:item.id)
                input["snapshotBefore"] = idx == 0
                input["file"] = entry.id
                input["stamp"] = entry.file.stamp
                input["project"] = match.project.id
                input["revision"] = version
                input["approved"] = true
                let result:PublishedFile = try await Core.call(.updateLocal,input) {stage,fraction in
                    report(entry.name+" · "+stage,(Double(idx)+fraction)/Double(available.count))
                }
                if store.settings.favorites.remove(entry.key) != nil {store.settings.favorites.insert(storageKey(result.id))}
                count += 1
            }
            return "已更新 \(count) 项，原文件保存在实例的 PCL/ResourceBackups 文件夹。"
        }
    }
    func completeDependencies() {
        guard canWrite else {return}
        var input = scope.input
        input["approved"] = true
        input["useCurseForge"] = true
        showingGraph = false
        store.perform("补全 "+item.id+" 的模组依赖",kind:.transfer,key:"fill:"+store.resourceScope(item.id),scope:store.resourceScope(item.id),writesGroup:true) {report in
            let result:PublishedFile = try await Core.call(.completeDependencies,input,report:report)
            store.resourcesChanged()
            return result.id
        }
    }
    func load() async {
        generation = UUID()
        lookupTask?.cancel()
        checking = false
        problem = nil
        clearSelection()
        renaming = nil
        detail = nil
        showingGraph = false
        inventory = nil
        graph = nil
        mods = [:]
        worlds = nil
        matches = [:]
        #if WORKBENCH_CHECKS
        if store.preview {previewResources();return}
        #endif
        do {
            let data:LocalInventory = try await Core.call(.localResources,scope.input)
            guard scope.current(store),!Task.isCancelled else {return}
            inventory = data
            selected = reselect.intersection(data.items.map(\.id))
            reselect.removeAll()
            if pane == .worlds {
                let details:Details = try await Core.call(.inspect,scope.input)
                if scope.current(store),!Task.isCancelled {worlds = details}
            }
            if pane == .mods {await readGraph(rebuild:false,show:false)}
            guard !Task.isCancelled,scope.current(store) else {return}
            if supportsUpdates && store.settings.matchLocalUpdates == true {findUpdates(quiet:true)}
        } catch where Task.isCancelled {return}
        catch {problem = error.localizedDescription}
    }
    func readGraph(rebuild:Bool,show:Bool) async {
        guard !store.preview,scope.current(store),!indexing else {return}
        indexing=true
        defer {indexing=false}
        var input = scope.input
        input["graph"] = true
        input["rebuild"] = rebuild
        do {
            let value:DependencyGraph = try await Core.call(.dependencies,input)
            guard scope.current(store),!Task.isCancelled else {return}
            graph = value
            mods = Dictionary(uniqueKeysWithValues:value.mods.map{($0.id,$0)})
            if show {showingGraph = true}
            if rebuild {store.show("依赖索引已更新，读取 \(value.archivesRead) 个文件。")}
        } catch where Task.isCancelled {return}
        catch {problem = error.localizedDescription}
    }
}
