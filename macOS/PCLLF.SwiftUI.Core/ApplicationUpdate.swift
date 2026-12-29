// SPDX-License-Identifier: MPL-2.0
import AppKit
import Security
import Darwin

enum ReleaseSource:String,Codable,CaseIterable {
    case cnb,github
    var title:String {self == .cnb ? "CNB 国内镜像":"GitHub"}
}
struct LauncherCatalog:Decodable {
    struct Entry:Decodable,Identifiable,Equatable {
        let tag,version,title,date,notes:String
        let preview,newer,allowed:Bool
        let file,digest:String?
        let size:Int64?
        var id:String {tag}
        var installable:Bool {allowed && newer && digest != nil && file != nil && (size ?? 0)>0}
    }
    let source:ReleaseSource
    let items:[Entry]
    var offer:Entry? {items.first(where:\.installable)}
}
struct UpdateSettings:Codable,Equatable {
    var automatic=true
    var preview=false
    var source=ReleaseSource.cnb
    var arguments:Parameters {["version":Package.version,"preview":preview,"source":source.rawValue]}
}

enum ApplicationUpdate {
    struct Seal:Equatable {
        let version:String
        let team:String?
        let hash:Data
        let device:dev_t
        let inode:ino_t
    }

    static func inspect(_ url:URL,expected:String) throws ->Seal {
        var info=stat()
        guard url.isFileURL, url.pathExtension=="app",
              url.standardizedFileURL==url.resolvingSymlinksInPath().standardizedFileURL,
              lstat(url.path,&info)==0, info.st_mode & S_IFMT == S_IFDIR else {
            throw WorkbenchError("应用已移动或路径经过链接，请重新选择更新。")
        }
        let plist=url.appendingPathComponent("Contents/Info.plist")
        let data=try Data(contentsOf:plist)
        guard data.count<=1024*1024,
              let fields=try PropertyListSerialization.propertyList(from:data,format:nil) as? [String:Any],
              fields["CFBundleIdentifier"] as? String=="org.pcllf.workbench.macos",
              fields["CFBundleExecutable"] as? String=="Workbench",
              fields["CFBundlePackageType"] as? String=="APPL",
              fields["CFBundleShortVersionString"] as? String==expected else {
            throw WorkbenchError("下载的应用标识或版本与发行记录不一致。")
        }
        let os=ProcessInfo.processInfo.operatingSystemVersion
        if let required=fields["LSMinimumSystemVersion"] as? String,
           "\(os.majorVersion).\(os.minorVersion).\(os.patchVersion)".compare(required,options:.numeric) == .orderedAscending {
            throw WorkbenchError("该版本需要 macOS \(required) 或更高版本。")
        }
        var code:SecStaticCode?
        var signature:CFDictionary?
        let flags=SecCSFlags(rawValue:kSecCSStrictValidate|kSecCSCheckAllArchitectures|kSecCSCheckNestedCode)
        guard SecStaticCodeCreateWithPath(url as CFURL,[],&code)==errSecSuccess,let code,
              SecStaticCodeCheckValidity(code,flags,nil)==errSecSuccess,
              SecCodeCopySigningInformation(code,SecCSFlags(rawValue:kSecCSSigningInformation),&signature)==errSecSuccess,
              let signing=signature as? [String:Any],
              let digest=signing[kSecCodeInfoUnique as String] as? Data else {
            throw WorkbenchError("应用签名无效，已停止更新。")
        }
        return Seal(version:expected,team:signing[kSecCodeInfoTeamIdentifier as String] as? String,hash:digest,device:info.st_dev,inode:info.st_ino)
    }

    private static func checkPublisher(_ next:Seal,against current:Seal) throws {
        if let publisher=current.team, next.team != publisher {
            throw WorkbenchError("开发者团队与当前应用不同，已停止更新。")
        }
    }

    struct Ready:Identifiable {
        let id=UUID()
        let current,new:URL
        let before,after:Seal
        let release:LauncherCatalog.Entry
        var warning:String {
            after.team.map{"开发者团队  "+$0} ?? "此更新使用临时签名，系统无法确认开发者身份。请核对官方发行记录和文件摘要。"
        }
        func discard() {
            let folder=new.deletingLastPathComponent()
            guard folder.lastPathComponent.hasPrefix(".pcllf-update-"),
                  folder.deletingLastPathComponent()==current.deletingLastPathComponent(),
                  let seal=try? inspect(new,expected:after.version),seal==after else {return}
            try? FileManager.default.removeItem(at:folder)
        }
    }

    static func prepare(current:URL,version:String,download:URL,release:LauncherCatalog.Entry) throws ->Ready {
        guard release.installable else {throw WorkbenchError("所选发行版没有可用的 Mac 更新。")}
        let before=try inspect(current,expected:version)
        let after=try inspect(download,expected:release.version)
        try checkPublisher(after,against:before)
        return Ready(current:current,new:download,before:before,after:after,release:release)
    }

    // Stage beside the existing bundle so the publication is an atomic swap.
    // The old application stays available even after a successful relaunch.
    static func publish(_ candidate:Ready,open:(URL) async throws ->Void) async throws ->URL {
        let app=candidate.current, new=candidate.new
        let parent=app.deletingLastPathComponent()
        let recovery=parent.appendingPathComponent("PCLLF-\(candidate.before.version)-\(candidate.id.uuidString.prefix(8)).app",isDirectory:true)
        guard new.deletingLastPathComponent().deletingLastPathComponent()==parent,
              new.deletingLastPathComponent().lastPathComponent.hasPrefix(".pcllf-update-"),
              try inspect(app,expected:candidate.before.version)==candidate.before,
              try inspect(new,expected:candidate.after.version)==candidate.after else {
            throw WorkbenchError("应用在确认后发生变化，请重新检查。")
        }
        try checkPublisher(candidate.after,against:candidate.before)
        guard renamex_np(new.path,app.path,UInt32(RENAME_SWAP))==0 else {
            throw WorkbenchError("无法原子替换应用。请确认所在磁盘可写，且支持文件交换。")
        }
        do {
            guard try inspect(app,expected:candidate.after.version)==candidate.after else {
                throw WorkbenchError("交换后签名身份发生变化。")
            }
            try await open(app)
        } catch {
            var prior=stat(),next=stat()
            if lstat(new.path,&prior)==0,prior.st_ino==candidate.before.inode,prior.st_dev==candidate.before.device,
               lstat(app.path,&next)==0,next.st_ino==candidate.after.inode,next.st_dev==candidate.after.device,
               renamex_np(new.path,app.path,UInt32(RENAME_SWAP))==0 {
                throw WorkbenchError("新版本未能启动，已恢复原版。"+error.localizedDescription)
            }
            throw WorkbenchError("更新未完成，请在访达中检查原版备份 "+new.path)
        }
        if renamex_np(new.path,recovery.path,UInt32(RENAME_EXCL))==0 {
            _ = rmdir(new.deletingLastPathComponent().path)
            return recovery
        }
        return new
    }
}

@MainActor final class UpdateCenter:ObservableObject {
    @Published private(set) var catalog:LauncherCatalog?
    @Published private(set) var checking=false
    @Published private(set) var failed:String?
    @Published var staged:ApplicationUpdate.Ready?
    @Published var applying=false
    private var checkTask:Task<Void,Never>?
    private var generation=UUID()

    func check(_ store:WorkbenchStore,automatic:Bool=false) {
        guard !store.preview else {return}
        checkTask?.cancel()
        let policy=store.settings.updates ?? UpdateSettings()
        let key=UUID()
        generation=key
        checking=true
        failed=nil
        catalog=nil
        checkTask=Task { [weak store] in
            defer {if generation==key {checking=false}}
            do {
                let reply:LauncherCatalog=try await Core.call(.launcherUpdate,policy.arguments)
                guard let store,!Task.isCancelled,key==generation,policy==(store.settings.updates ?? UpdateSettings()) else {return}
                catalog=reply
                if automatic,let offer=reply.offer {store.show("发现可用更新 \(offer.tag)，前往设置 → 更新查看。")}
            } catch where !Task.isCancelled {
                if key==generation {failed=error.localizedDescription}
            } catch {}
        }
    }

    func download(_ release:LauncherCatalog.Entry,store:WorkbenchStore) {
        guard let catalog,release.installable,staged==nil,!store.preview,!store.locked else {return}
        let app=Bundle.main.bundleURL.resolvingSymlinksInPath()
        let settings=store.settings.updates ?? UpdateSettings()
        var args=settings.arguments
        args["source"]=catalog.source.rawValue
        args["digest"]=release.digest
        args["tag"]=release.tag
        args["action"]="download"
        args["approved"]=true
        store.perform("下载工作台 "+release.tag,kind:.transfer,key:"launcherUpdate") { [self] report in
            let stage=app.deletingLastPathComponent().appendingPathComponent(".pcllf-update-"+UUID().uuidString,isDirectory:true)
            do {
                try FileManager.default.createDirectory(at:stage,withIntermediateDirectories:false,attributes:[.posixPermissions:0o700])
            } catch {throw WorkbenchError("不能在应用旁暂存更新。请将启动器移到可写的应用程序目录。")}
            var keep=false
            defer {if !keep {try? FileManager.default.removeItem(at:stage)}}
            var input=args
            input["root"]=stage.path
            let file:LocalPath=try await Core.call(.launcherUpdate,input,report:report)
            let loaded=URL(fileURLWithPath:file.path,isDirectory:true)
            guard loaded.deletingLastPathComponent().standardizedFileURL==stage.standardizedFileURL else {
                throw WorkbenchError("下载目录不匹配。")
            }
            let candidate=try await Task.detached(priority:.utility) {
                try ApplicationUpdate.prepare(current:app,version:Package.version,download:loaded,release:release)
            }.value
            try Task.checkCancellation()
            keep=true
            staged=candidate
            return "已校验更新，请在「设置 → 更新」确认安装。"
        }
    }

    func apply(_ store:WorkbenchStore) {
        guard let staged,!store.locked,!applying,!store.exportingLog,store.lobby.room==nil else {return}
        applying=true
        store.updatingApplication=true
        Task {
            do {
                _=try await ApplicationUpdate.publish(staged) {url in
                    let config=NSWorkspace.OpenConfiguration()
                    config.createsNewApplicationInstance=true
                    config.activates=true
                    _=try await NSWorkspace.shared.openApplication(at:url,configuration:config)
                }
                self.staged=nil
                applying=false
                store.updatingApplication=false
                NSApp.terminate(nil)
            } catch {
                applying=false
                store.updatingApplication=false
                store.failure=Message(text:error.localizedDescription)
            }
        }
    }
}
