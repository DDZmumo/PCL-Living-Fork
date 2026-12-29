// SPDX-License-Identifier: MPL-2.0
import Foundation
import Darwin

@MainActor enum ProtectionChecks {
    static func run(_ base:URL) async throws {
        let check=WorkbenchTests.require, files=FileManager.default
        let root=base.resolvingSymlinksInPath().appendingPathComponent("历史验证 "+UUID().uuidString)
        let id="Demo"
        let instance=root.appendingPathComponent("versions/"+id)
        let world=instance.appendingPathComponent("saves/世界一")
        try files.createDirectory(at:world,withIntermediateDirectories:true)
        defer {try? files.removeItem(at:root)}
        func file(_ name:String)->URL {instance.appendingPathComponent(name)}
        func write(_ name:String,_ content:String)throws {
            let url=file(name)
            try files.createDirectory(at:url.deletingLastPathComponent(),withIntermediateDirectories:true)
            try Data(content.utf8).write(to:url,options:.atomic)
        }
        func read(_ name:String)throws ->String {try String(contentsOf:file(name),encoding:.utf8)}
        try write("Demo.json",#"{"id":"Demo","clientVersion":"1.21.4","libraries":[]}"#)
        try write("Demo.jar","demo")
        try write("PCL/config.json","{}")
        try write("config/local.toml","value=1")
        try write("mods/测试.jar","mod")
        try write("resourcepacks/纹理.zip","pack")
        try write("shaderpacks/光影.zip","shader")
        try write("saves/世界一/level.dat","test")
        try write("saves/世界一/文件","old")
        let input:Parameters=["root":root.path,"id":id]
        func args(_ action:String,_ extra:Parameters=[:])->Parameters {
            input.merging(["action":action]){_,new in new}.merging(extra){_,new in new}
        }
        func history(_ action:String,_ extra:Parameters=[:]) async throws -> String {
            let result:PublishedFile=try await Core.call(.history,args(action,extra))
            return result.id
        }
        func list() async throws ->[HistoryList.Point] {
            let value:HistoryList=try await Core.call(.history,args("list"))
            return value.points
        }
        func worlds() async throws ->[Details.Point] {
            let value:Details=try await Core.call(.inspect,input)
            return value.backups
        }
        func detail(_ point:String) async throws ->HistoryReview {
            try await Core.call(.history,args("details",["point":point]))
        }
        func restore(_ preview:HistoryReview) async throws ->String {
            try await history("restore",["approved":true,"point":preview.id,"proof":preview.proof])
        }
        func reject(_ name:String,_ body:()async throws->Void) async throws {
            do {try await body()} catch is WorkbenchError {return}
            throw WorkbenchError("应拒绝 "+name)
        }
        let point=try await history("capture",["label":"安装光影前"])
        let initial=try await list()
        try check(initial.count==1 && initial[0].manual && initial[0].id==point,"手动环境还原点")
        try write("mods/extra.jar","new")
        try write("config/local.toml","value=2")
        try files.removeItem(at:file("resourcepacks/纹理.zip"))
        try write("shaderpacks/光影.zip","new shader")
        try write("config/xaero/waypoint.cfg","keep")
        try write("screenshots/pic.png","keep")
        let changed=try await detail(point)
        try check(changed.changeCount==4,"环境差异只包括声明范围")
        try await reject("未经确认的还原"){_ = try await history("restore",["point":point,"proof":changed.proof])}
        try await reject("跨隔离策略覆盖") {
            let _:HistoryReview=try await Core.call(.history,args("details",["point":point,"shared":true]))
        }
        try write("config/local.toml","value=3")
        try await reject("过期的还原确认"){_ = try await restore(changed)}
        let undo=try await restore(try await detail(point))
        try check(try read("config/local.toml")=="value=1" && read("resourcepacks/纹理.zip")=="pack" &&
                  read("shaderpacks/光影.zip")=="shader" && !files.fileExists(atPath:file("mods/extra.jar").path),"还原创建替换和删除")
        try check(try read("saves/世界一/文件")=="old" && read("config/xaero/waypoint.cfg")=="keep" &&
                  read("screenshots/pic.png")=="keep","还原不修改世界、地图标记和截图")
        _ = try await restore(try await detail(undo))
        try check(try read("config/local.toml")=="value=3" && read("mods/extra.jar")=="new","还原撤回")
        _ = try await history("delete",["points":[undo],"approved":true])
        let launch=try await ProtectedGame.prepare(input)
        let child=Process()
        child.executableURL=URL(fileURLWithPath:"/bin/sleep")
        child.arguments=["90"]
        try child.run()
        defer {if child.isRunning {child.terminate()}}
        var process=launch
        process.session=try await process.track(child.processIdentifier)
        try await reject("运行期间备份"){_ = try await history("capture")}
        child.terminate();child.waitUntilExit()
        _ = try await process.finish(normal:true,report:{_,_ in})
        let points=try await list()
        try check(points.contains{$0.id==launch.point && $0.healthy},"正常运行标志")
        let before=try await worlds()
        try check(before.count==1 && before[0].reason=="正常退出后","正常退出自动备份")
        let ignore=try await ProtectedGame.prepare(args("prepare",["protection":["autoHistory":false]]))
        try check(ignore.point==nil,"关闭自动还原点")
        _ = try await ignore.finish(normal:false,report:{_,_ in})
        try check(try await worlds().count==1,"异常退出不自动覆盖备份")
        let manual:PublishedFile=try await Core.call(.backup,args("manual",["world":"世界一"]))
        try write("saves/世界一/文件","second")
        let review:WorldPointDetails=try await Core.call(.worldBackup,args("details",["point":manual.id]))
        let restored:PublishedFile=try await Core.call(.worldBackup,args("restore",["point":manual.id,"approved":true,"signature":review.signature]))
        try check(restored.id.contains("还原") && (try read("saves/世界一/文件"))=="old","世界原位恢复")
        let after=try await worlds()
        try check(after.contains{$0.reason=="恢复前自动保存"},"世界原位还原前留档")
        let _:PublishedFile=try await Core.call(.worldBackup,args("delete",["points":[manual.id],"approved":true]))
        let kept=try await worlds()
        try check(!kept.contains{$0.id==manual.id},"删除指定世界备份")
        let limit:Parameters=["protection":["historyLimit":1,"worldLimit":1]]
        for _ in 0..<2 {
            let game=try await ProtectedGame.prepare(args("prepare",limit))
            _ = try await game.finish(normal:true,report:{_,_ in})
        }
        let pruned=try await list()
        try check(pruned.count==2 && pruned.contains{$0.manual && $0.id==point},"保留最近自动点与所有手动点")
        try check(try await worlds().count==1,"自动世界备份份数限制")
        try await backupLocation(base,root:root,input:input,point:point)
        let descriptor=open(root.appendingPathComponent(".workbench/.locks/Demo.lock").path,O_RDONLY|O_NONBLOCK|O_NOFOLLOW)
        guard descriptor>=0,flock(descriptor,LOCK_EX|LOCK_NB)==0 else {throw WorkbenchError("测试锁不可用。")}
        defer {close(descriptor)}
        try await reject("另一个进程持锁时修改环境"){_ = try await history("capture")}
        print("PASS 03 environment capture, scope, stale review, undo, retention and cross-process lease")
        print("PASS 05 world auto/manual backups, process tracking, retention, restore-in-place and safety copy")
    }

    private static func backupLocation(_ base:URL,root:URL,input:Parameters,point:String) async throws {
        let check=WorkbenchTests.require,files=FileManager.default
        let mounted=ProcessInfo.processInfo.environment["WORKBENCH_TEST_VOLUME"]
        let container=mounted.map{URL(fileURLWithPath:$0)} ?? base
        let folder=container.resolvingSymlinksInPath().appendingPathComponent("备份目标 "+UUID().uuidString)
        try files.createDirectory(at:folder,withIntermediateDirectories:false)
        defer {try? files.removeItem(at:folder)}
        let alias=root.appendingPathComponent(".workbench/backup-storage.json")
        try Data(#"{"schema":1,"root":"/not-authorized"}"#.utf8).write(to:alias)
        let status:BackupLocation=try await Core.call(.backupStorage,input)
        try check(status.path==LaunchCommand.absolutePath(root.appendingPathComponent(".workbench")) && !status.external,
                  "外来实例的 JSON 无法重定向备份")
        let savedWorld=root.appendingPathComponent("saves/共享世界")
        try files.createDirectory(at:savedWorld,withIntermediateDirectories:true)
        try Data("world".utf8).write(to:savedWorld.appendingPathComponent("level.dat"))
        var shared=input;shared["shared"]=true;shared["world"]="共享世界"
        let world:PublishedFile=try await Core.call(.backup,shared)
        var preview=input
        preview["action"]="preview"
        preview["destination"]=try ResourceExport.destination(folder)
        let personal=folder.appendingPathComponent("keep.txt")
        try Data("keep".utf8).write(to:personal)
        let blocked:BackupLocation.Review?=try? await Core.call(.backupStorage,preview)
        try check(blocked==nil && files.fileExists(atPath:personal.path),"拒绝非空目标目录")
        try files.removeItem(at:personal)
        let review:BackupLocation.Review=try await Core.call(.backupStorage,preview)
        var move=preview
        move["action"]="move";move["proof"]=review.proof
        let unconfirmed:BackupLocation.Result?=try? await Core.call(.backupStorage,move)
        try check(unconfirmed==nil && review.count>0 && review.bytes>0,"备份迁移需要明确确认")
        var snapshot=input;snapshot["action"]="capture"
        let _:PublishedFile=try await Core.call(.history,snapshot)
        move["approved"]=true
        let expired:BackupLocation.Result?=try? await Core.call(.backupStorage,move)
        try check(expired==nil,"新增还原点使旧的备份位置预览失效")
        let next:BackupLocation.Review=try await Core.call(.backupStorage,preview)
        move["proof"]=next.proof
        let lease=open(root.appendingPathComponent(".workbench/.locks/.storage.lock").path,O_RDONLY|O_NONBLOCK|O_NOFOLLOW)
        guard lease>=0,flock(lease,LOCK_SH|LOCK_NB)==0 else {throw WorkbenchError("测试迁移锁不可用。")}
        let held:BackupLocation.Result?=try? await Core.call(.backupStorage,move)
        close(lease)
        try check(held==nil,"读写备份期间排斥迁移")
        let result:BackupLocation.Result=try await Core.call(.backupStorage,move)
        try check(result.path==LaunchCommand.absolutePath(folder) && result.count==next.count && result.clean &&
                  files.fileExists(atPath:alias.path),"完整复制世界和环境，其他文件原地保留")
        let token=folder.appendingPathComponent(".pcllf-backup-owner")
        let bytes=try Data(contentsOf:token)
        try Data(repeating:48,count:32).write(to:token,options:.atomic)
        let replaced:BackupLocation?=try? await Core.call(.backupStorage,input)
        try check(replaced==nil && files.fileExists(atPath:token.path),"拒绝已替换的外置目录，不覆盖现有标记")
        try bytes.write(to:token,options:.atomic)
        let sharedResult:Details=try await Core.call(.inspect,shared)
        let isolated:Details=try await Core.call(.inspect,input)
        try check(sharedResult.backups.contains{$0.id==world.id} && isolated.backups.count==1,
                  "外置共享和隔离备份互不串用")
        let _:PublishedFile=try await Core.call(.history,snapshot)
        var local=input;local["local"]=true;local["action"]="preview"
        let back:BackupLocation.Review=try await Core.call(.backupStorage,local)
        local["proof"]=back.proof;local["approved"]=true;local["action"]="move"
        let returned:BackupLocation.Result=try await Core.call(.backupStorage,local)
        var listing=input;listing["action"]="list"
        let history:HistoryList=try await Core.call(.history,listing)
        try check(returned.path.hasPrefix(LaunchCommand.absolutePath(root)+"/.workbench/") && history.points.contains{$0.id==point} &&
                  !files.fileExists(atPath:token.path),"迁回游戏磁盘后能跨进程读取原有还原点")
        print("PASS 03/05 combined backup storage, shared scopes, reservation, stale plans, volume identity and return move")
    }
}
