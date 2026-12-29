// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

// Exercise the real one-child-per-command transport. Test content is local,
// does not include a Minecraft distribution, and must not need a network.
@MainActor func instanceMigrationChecks() async throws {
    let files = FileManager.default
    let root = files.temporaryDirectory.appendingPathComponent("PCLLF-conversion-"+UUID().uuidString).resolvingSymlinksInPath()
    let id = "测试客户端"
    let instance = root.appendingPathComponent("versions/"+id)
    try files.createDirectory(at:instance,withIntermediateDirectories:true)
    defer {try? files.removeItem(at:root)}
    func require(_ condition:Bool,_ reason:String)throws {
        guard condition else {throw WorkbenchError("实例迁移验证失败 · "+reason)}
    }
    func expectError(_ operation:() async throws -> Void) async throws {
        do {try await operation()} catch is WorkbenchError {return}
        throw WorkbenchError("实例迁移缺少预期的错误处理。")
    }
    let forge = DownloadableComponent(game:"1.21.1",kind:"forge",version:"52.1.0")
    let neo = DownloadableComponent(game:"1.21.1",kind:"neoforge",version:"21.1.269")
    let opti = DownloadableComponent(game:"1.21.1",kind:"optifine",version:"OptiFine_1.21.1_HD_U_J1.jar")
    try require(forge.changelog?.host == "maven.minecraftforge.net" && forge.fileName == "forge-1.21.1-52.1.0-installer.jar" &&
                neo.changelog?.lastPathComponent == "neoforge-21.1.269-changelog.txt" &&
                opti.changelog?.query == "f=OptiFine_1.21.1_HD_U_J1.jar" &&
                DownloadableComponent(game:"1.21.1",kind:"forge",version:"../redirect").changelog == nil,
                "独立组件文件名与官方更新日志")
    let fixtureToken = "synthetic-test-only"
    let pipe = try GameProcess.legacyArguments(["-Xmx1G","-cp","/test/client.jar","net.minecraft.client.main.Main",
                                                 "--username","Player","--accessToken","${auth_access_token}"],token:fixtureToken)
    try require(!pipe.argv.joined().contains(fixtureToken) && pipe.argv.last == "pcllf.mac.LegacyBootstrap" &&
                pipe.payload.prefix(4) == Data("PCL8".utf8) && pipe.payload.suffix(fixtureToken.utf8.count) == Data(fixtureToken.utf8),
                "Java 8 启动桥与标准输入令牌")
    try await expectError {
        _ = try GameProcess.legacyArguments(["-cp","/test/client.jar","other.Main","--accessToken","${auth_access_token}"],token:fixtureToken)
    }
    try require(LegacyVersion.choices("1.12.2") == [.liteLoader] && LegacyVersion.choices("1.18.2") == [.fabric],
                "旧版加载器范围")
    var project = Project(id:"sample",title:"Create",author:"",summary:"",kind:"mod",downloads:1)
    project.slug = "create";project.wikiID = 2021;project.translatedName = "机械动力"
    let formats = (0...4).map{project.suggestedName("create.jar",style:$0)}
    try require(formats == ["【机械动力】create.jar","[机械动力] create.jar","机械动力-create.jar","create-机械动力.jar","create.jar"],
                "五种资源文件名格式")
    let file = LocalInventory.Entry(id:"create.jar.disabled",detail:"",date:"",stamp:"test",directory:false,size:12,icon:nil)
    var mod = DependencyGraph.Mod(id:file.id,name:"Create",version:"1",summary:"示例",icon:nil,enabled:false,
                                  loaderIDs:["create"],requires:[],dependents:[],issues:[])
    mod.translatedName = "机械动力"
    var row = ManagedEntry(file:file,mod:mod,world:nil,match:nil,key:"test",locked:false,favorite:false,modStyle:0)
    try require(row.name == "机械动力" && row.title.contains("create"),"模组标题显示译名")
    row.modStyle = 1
    try require(row.name == "create" && row.title.contains("机械动力") && row.id == file.id,"模组标题显示文件名并保留原始标识")
    try require(CommunityNames.showBanner(.mods,enabled:nil,reviewing:false,hidden:false) &&
                !CommunityNames.showBanner(.mods,enabled:false,reviewing:false,hidden:false) &&
                !CommunityNames.showBanner(.mods,enabled:true,reviewing:true,hidden:false) &&
                CommunityNames.showBanner(.packs,enabled:false,reviewing:false,hidden:false),"模组更新提醒开关与筛选")
    var transfer = TransferPreferences()
    transfer.threads = 3
    transfer.files = .mirror
    for (speed,kib) in [(0,102),(14,1536),(15,2048),(31,10240),(32,11264),(41,20480),(42,0)] {
        transfer.speed = speed
        try require(transfer.limitKiB == kib,"限速档位")
    }
    let requests = TransferPreferences.attach(transfer,to:[:],for:.install)
    try require((requests["transfers"] as? Parameters)?["threads"] as? Int == 3 &&
                TransferPreferences.attach(transfer,to:[:],for:.account).isEmpty,"下载偏好与登录隔离")
    let stored = try JSONEncoder().encode(transfer)
    try require(try JSONDecoder().decode(TransferPreferences.self,from:stored) == transfer,"下载偏好持久化")
    func write(_ relative:String,_ value:String) throws {
        let file = instance.appendingPathComponent(relative)
        try files.createDirectory(at:file.deletingLastPathComponent(),withIntermediateDirectories:true)
        try Data(value.utf8).write(to:file,options:.atomic)
    }
    try write(id+".json",#"{"id":"1.21.1","clientVersion":"1.21.1","mainClass":"net.minecraft.client.main.Main","libraries":[]}"#)
    try write(id+".jar","fixture-only")
    try write("config/options.json",#"{"private":1,"shared":1}"#)
    try write("config/accounts.json","never include")
    try write("screenshots/personal.png","personal")
    let scope = InstanceRevision(root:root.path,volume:"",id:id,revision:0)
    let current:InstalledComponents = try await Core.call(.components,scope.input.merging(["action":"status"]){_,new in new})
    var choice = current.options
    choice.change(.fabric,"0.20.1")
    try require(current.loader == "vanilla" && current.changes(choice).count == 1,"读取已安装原版")
    struct Change:Decodable {let preview:String;let requiresInstaller:Bool}
    var request = current.request(choice,scope:scope)
    let change:Change = try await Core.call(.components,request)
    try require(!change.requiresInstaller && change.preview.count == 64,"组件差异预览")
    request["action"] = "apply"
    request["preview"] = "stale"
    try await expectError {let _:PublishedFile = try await Core.call(.components,request)}
    var args = scope.input
    args["action"] = "scan"
    let scan:PackExportInventory = try await Core.call(.packExport,args)
    try require(scan.defaults.count == 1 && scan.files.count == 2 && !scan.files.contains{$0.path.contains("accounts")},
                "默认选择与敏感文件隔离")
    func save(_ format:PackFormat,_ version:String) async throws ->URL {
        var export = args
        export["action"] = "preview"
        export["format"] = format.rawValue
        export["title"] = "示例"
        export["version"] = version
        export["files"] = scan.defaults.sorted()
        export["signature"] = scan.signature
        let preview:PackExportReview = try await Core.call(.packExport,export)
        let name = "sample-"+format.rawValue+"."+format.suffix
        export["action"] = "export"
        export["name"] = name
        export["destination"] = try ResourceExport.destination(root)
        export["approved"] = true
        export["proof"] = preview.proof
        let saved:PublishedFile = try await Core.call(.packExport,export)
        try require(saved.id == name,"整合包导出")
        let url = root.appendingPathComponent(name)
        let result:ModpackPreview = try await Core.call(.modpack,["archive":url.path,"action":"preview"])
        try require(result.minecraft == "1.21.1" && result.overrides == 1,"导出文件回读")
        if format == .mmc {
            try require(result.components?.first?.uid == "net.minecraft" && result.notices.count >= 2,
                        "转换前显示 MMC 组件与行为差异")
        }
        try await expectError {let _:PublishedFile = try await Core.call(.packExport,export)}
        return url
    }
    let original = try await save(.modrinth,"1")
    _ = try await save(.mmc,"1")
    _ = try await save(.mcbbs,"1")
    _ = try await save(.curseforge,"1")
    let next = root.appendingPathComponent("update.mrpack")
    let candidate = root.appendingPathComponent("overrides/config")
    try files.createDirectory(at:candidate,withIntermediateDirectories:true)
    try Data(#"{"private":1,"shared":3}"#.utf8).write(to:candidate.appendingPathComponent("options.json"))
    let document = #"{"formatVersion":1,"game":"minecraft","name":"示例","versionId":"2","files":[],"dependencies":{"minecraft":"1.21.1"}}"#
    try Data(document.utf8).write(to:root.appendingPathComponent("modrinth.index.json"))
    let zip = Process()
    zip.currentDirectoryURL = root
    zip.executableURL = URL(fileURLWithPath:"/usr/bin/zip")
    zip.arguments = ["-q","-X",next.lastPathComponent,"modrinth.index.json","overrides/config/options.json"]
    zip.environment = ["PATH":"/usr/bin:/bin"]
    try zip.run()
    zip.waitUntilExit()
    try require(zip.terminationStatus == 0,"生成隔离整合包")
    let mine = #"{"private":2,"shared":2}"#
    try write("config/options.json",mine)
    let session = try PackageSession(PackageSource(archive:next),original:original)
    let status:PackageStatus = try await Core.call(.packUpdate,scope.input.merging(["action":"status"]){_,new in new})
    try require(status.needsOriginal,"识别缺失的原始作者记录")
    let review:PackageReview = try await Core.call(.packUpdate,session.request(scope,action:"preview"))
    guard let conflict = review.changes.first(where:{$0.path == "config/options.json"}),let key = conflict.keys?.first else {
        throw WorkbenchError("未识别个人配置与作者版本的冲突。")
    }
    let edits = [conflict.id:PackageFileChoice(keys:[key.id])]
    var apply = session.request(scope,action:"apply",proof:review.proof,edits:edits)
    apply["approved"] = true
    let updated:PublishedFile = try await Core.call(.packUpdate,apply)
    try require(updated.id == id,"整合包更新提交")
    let json = instance.appendingPathComponent("config/options.json")
    let outcome = try JSONDecoder().decode([String:Int].self,from:Data(contentsOf:json))
    try require(outcome == ["private":2,"shared":3],"冲突逐键合并")
    let points:HistoryList = try await Core.call(.history,scope.input.merging(["action":"list"]){_,new in new})
    guard let point = points.points.first(where:{$0.label == "整合包更新前"}) else {throw WorkbenchError("未自动留档。")}
    var restore = scope.input
    restore["point"] = point.id
    restore["action"] = "details"
    let rollback:HistoryReview = try await Core.call(.history,restore)
    restore["proof"] = rollback.proof
    restore["approved"] = true
    restore["action"] = "restore"
    let _:PublishedFile = try await Core.call(.history,restore)
    try require(try String(contentsOf:json,encoding:.utf8) == mine,"整包更新回退")
    print("PASS 17 independent component names and vendor changelog addresses")
    print("PASS Swift IPC component preview, private exclusions, four-format round trip, configuration merge and rollback")
}
