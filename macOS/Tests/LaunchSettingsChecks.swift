// SPDX-License-Identifier: MPL-2.0
import AppKit
import Darwin

@MainActor enum LaunchSettingsChecks {
    static func check(_ ok:Bool,_ name:String) throws {
        if !ok {throw WorkbenchError("启动选项检查失败 · "+name)}
    }
    static func run(_ directory:URL) async throws {
        let storage = ProfileStorage(directory:directory.appendingPathComponent("Launch-"+UUID().uuidString))
        defer {try? FileManager.default.removeItem(at:storage.directory)}
        let store = WorkbenchStore(storage:storage,preview:true)
        let one = Instance(id:"本地",version:"1.21.1",loader:"原版",java:21,ready:true,needsJava:false,reason:"")
        let two = Instance(id:"共享",version:"1.21.1",loader:"Fabric",java:21,ready:true,needsJava:false,reason:"")
        store.sample([one,two])
        let previousScope = LocalScope(root:store.root.path,volume:"",id:one.id,revision:store.revision,pane:.mods)
        try check(previousScope.current(store) && store.gameFolder(one.id) == store.folder(one.id),"已有实例默认隔离")
        for mode in DefaultIsolation.allCases {
            store.settings.defaultIsolation = mode
            for loader in [Loader.vanilla,.fabric] {
                for snapshot in [true,false] {
                    let isolated = mode == .all || loader == .fabric && [.modded,.moddedOrSnapshots].contains(mode) ||
                        snapshot && [.snapshots,.moddedOrSnapshots].contains(mode)
                    let option = store.settings.initialOptions(loader:loader,snapshot:snapshot)
                    try check((option?.shared == true) != isolated,"默认规则 "+mode.title)
                    try check(store.settings.initialOptions(loader:loader,snapshot:snapshot,installsMods:true) == nil,
                              "包含预装内容的版本保持隔离")
                }
            }
        }
        store.settings.overrides[store.key(one.id)] = InstanceSettings(shared:true)
        store.settings.overrides[store.key(two.id)] = InstanceSettings(shared:true)
        try check(!previousScope.current(store) && store.gameFolder(one.id) == store.root &&
                  store.resourceScope(one.id) == store.resourceScope(two.id),"隔离切换后旧操作失效，资源任务共用同一队列")
        let scope = LocalScope(root:store.root.path,volume:"",id:one.id,revision:store.revision,pane:.mods,shared:true)
        try check(scope.current(store) && scope.input["shared"] as? Bool == true,"共享请求契约")
        try storage.save(store.settings)
        try check(try storage.load() == store.settings,"偏好往返")
        print("PASS isolation defaults, locked resource scopes and stale selection refusal")
        try await checkApprovals(store,item:one)
        try await checkJava(storage)
        try await checkPersonalOptions(store,source:one,target:two)
        try await checkScriptAndIcon(storage)
        try checkMovePreferences(storage)
        try await checkResources(storage)
        try await checkToolbox(storage)
        try await checkWindows()
    }

    private static func checkToolbox(_ storage:ProfileStorage) async throws {
        let root = storage.defaultRoot
        let pages = [
            "https://localhost/local","https://127.0.0.1/a","http://example.org/file","file:///tmp/download",
            "https://name:secret@example.org/asset","https://private.local/path"
        ]
        try check(pages.allSatisfy{ToolboxFileRequest.source($0) == nil},"下载地址预检")
        let url = "https://example.org/files/%E6%B5%8B%E8%AF%95.zip?signature=unused"
        try check(ToolboxFileRequest.suggestedName(url) == "测试.zip" && !ToolboxFileRequest.validName("../input") &&
                  !ToolboxFileRequest.validHash("short"),"文件名建议不包含地址查询参数")
        let request = try ToolboxFileRequest(url:URL(string:url)!,folder:root,name:"safe.zip",digest:"")
        try check(!request.taskKey.contains("signature") && request.fields["inode"] != nil,"下载任务标识与保存目录")
        let logs = root.appendingPathComponent("logs")
        try FileManager.default.createDirectory(at:logs,withIntermediateDirectories:true)
        let file = logs.appendingPathComponent("2026-01-01-1.log.gz")
        try Data("test".utf8).write(to:file)
        try FileManager.default.setAttributes([.modificationDate:Date(timeIntervalSinceNow:-864000)],ofItemAtPath:file.path)
        let current = logs.appendingPathComponent("latest.log")
        try Data("test".utf8).write(to:current)
        var fields:Parameters = ["root":root.path,"shared":true,"id":"本地","days":7]
        let scan:CleanupScan = try await Core.call(.gameCleanup,fields)
        guard let group = scan.groups.first(where:{$0.kind=="logs"}) else {throw WorkbenchError("未列出已归档日志")}
        try check(group.count == 1 && group.size == 4,"日志时间与类型")
        fields["groups"] = [group.id]
        fields["approved"] = true
        fields["action"] = "stage"
        let retained:CleanupReceipt = try await Core.call(.gameCleanup,fields)
        let folder = try retained.target(in:root)
        try check(FileManager.default.fileExists(atPath:folder.appendingPathComponent("logs/"+file.lastPathComponent).path) &&
                  FileManager.default.fileExists(atPath:current.path),"待清理文件的身份与相对位置")
        let released = await ToolboxMemory.releaseUnused()
        try check(released >= 0,"内存优化返回实际回收量")
        print("PASS manual download model, cleanup preview and verified staged folder, allocator returned \(released) bytes")
    }

    private static func checkResources(_ storage:ProfileStorage) async throws {
        var state = ResourceSelection(selected:[])
        let order = (0..<80).map(String.init)
        state.click("2",order:order,modifiers:[],toggle:false)
        state.click("8",order:order,modifiers:.command,toggle:false)
        try check(state.selected == ["2","8"],"截图普通点选与 ⌘ 追加选择")
        state.click("38",order:order,modifiers:.shift,toggle:false)
        try check(state.selected == Set(order[8...38]),"跨页连续选择")
        state.click("5",order:order,modifiers:[.shift,.command],toggle:false)
        try check(state.selected == Set(order[5...38]) && state.anchor == "8","反向扩展范围")
        state.click("9",order:order,modifiers:.command,toggle:false,double:true)
        try check(state.selected == ["9"],"双击只打开当前截图")
        state.click("9",order:order,modifiers:[],toggle:true)
        try check(state.selected.isEmpty,"复选框取消选择")
        let root = storage.defaultRoot
        var scope = LocalScope(root:root.path,volume:"",id:"本地",revision:0,pane:.schematics,shared:true)
        let dir = root.appendingPathComponent("schematics/建筑")
        try FileManager.default.createDirectory(at:dir,withIntermediateDirectories:true)
        let file = dir.appendingPathComponent("城堡.schem")
        try Data([10,0,0,0]).write(to:file)
        let top:LocalInventory = try await Core.call(.localResources,scope.input)
        guard let folder = top.items.first,let location = ResourceFolderLevel(folder) else {
            throw WorkbenchError("无法读取投影目录")
        }
        scope.folders = [location]
        let child:LocalInventory = try await Core.call(.localResources,scope.input)
        guard let entry = child.items.first else {throw WorkbenchError("子文件夹内容为空")}
        var rename = scope.input
        rename["file"] = entry.id
        rename["stamp"] = entry.stamp
        rename["name"] = "副本.schem"
        let renamed:PublishedFile = try await Core.call(.renameResource,rename)
        try check(renamed.id == "副本.schem" && !FileManager.default.fileExists(atPath:file.path),"投影子目录重命名")
        let fresh:LocalInventory = try await Core.call(.localResources,scope.input)
        var save = scope.input
        save["files"] = fresh.items.map{["file":$0.id,"stamp":$0.stamp]}
        save["destination"] = try ResourceExport.destination(storage.directory)
        save["outputName"] = "另存.schem"
        let _:PublishedFile = try await Core.call(.resourceExport,save)
        try check(try Data(contentsOf:storage.directory.appendingPathComponent("另存.schem")) == Data([10,0,0,0]),"子目录单项另存")
        print("PASS single, command, shift, range and double-click selection, bound folder navigation, rename and Save As IPC")
    }

    private static func checkMovePreferences(_ storage:ProfileStorage) throws {
        let root = storage.defaultRoot
        let other = storage.directory.appendingPathComponent("other")
        var choices = Preferences()
        let source = choices.instanceKey("One",in:root)
        let expected = InstanceSettings(java:"/java",memory:2048,icon:"Fabric",note:"我的实例",playerID:"demo")
        choices.overrides[source] = expected
        choices.favorites = [source,source+"/mods/new.jar",source+"-extra"]
        choices.selected[choices.directoryKey(root)] = "One"
        choices.relocatePreferences("One",to:"New",source:root,target:root,folder:LibraryFolder(path:"",volume:nil))
        let renamed = choices.instanceKey("New",in:root)
        try check(choices.overrides[source] == nil && choices.overrides[renamed] == expected &&
                  choices.favorites.contains(renamed+"/mods/new.jar") && choices.favorites.contains(source+"-extra") &&
                  choices.selected[choices.directoryKey(root)] == "New","改名后保留当前实例、个人设置和所属收藏")
        choices.relocatePreferences("New",to:"New",source:root,target:other,folder:LibraryFolder(path:other.path,volume:"other"))
        let moved = choices.instanceKey("New",in:other)
        try check(choices.overrides[moved] == expected && choices.overrides[renamed] == nil &&
                  choices.favorites.contains(moved) && choices.selected[choices.directoryKey(other)] == "New" &&
                  choices.selected[root.path] == nil && choices.libraryFolders?.count == 2,"跨目录迁移后绑定新卷")
        print("PASS instance settings, favorites, selection and volume identity after rename or move")
    }

    private static func checkScriptAndIcon(_ storage:ProfileStorage) async throws {
        let fm = FileManager.default
        let image = storage.directory.appendingPathComponent("image.png")
        let png = Data(base64Encoded:"iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a83sAAAAASUVORK5CYII=")!
        try png.write(to:image)
        let key = try CustomInstanceIcon.save(image,in:storage)
        try fm.removeItem(at:image)
        try check(CustomInstanceIcon.read(key,in:storage)?.width == 1 && CustomInstanceIcon.read("../image",in:storage) == nil,
                  "本机缩略图不依赖原图，拒绝路径输入")
        try Data("invalid".utf8).write(to:image)
        try await reject("伪造的图片"){_ = try CustomInstanceIcon.save(image,in:storage)}
        try fm.removeItem(at:image)
        try fm.createSymbolicLink(at:image,withDestinationURL:CustomInstanceIcon.location(key,in:storage)!)
        try await reject("图标链接"){_ = try CustomInstanceIcon.save(image,in:storage)}

        let root = storage.directory.appendingPathComponent("Script ' $(touch SHOULD_NOT_EXIST)")
        let version = root.appendingPathComponent("versions/One")
        let jar = version.appendingPathComponent("One.jar")
        let manifest = version.appendingPathComponent("One.json")
        try fm.createDirectory(at:version,withIntermediateDirectories:true)
        try Data("fixture".utf8).write(to:jar)
        try Data("{}".utf8).write(to:manifest)
        let java = root.appendingPathComponent("bin/java")
        try fm.createDirectory(at:java.deletingLastPathComponent(),withIntermediateDirectories:true)
        // This first-party shell fixture only records argv-file input. Neither
        // a JVM nor any game code is executed by the script integration check.
        let child = """
        #!/bin/sh
        set -eu
        [ "$1" = "@/dev/stdin" ]
        [ -d "$TMPDIR/java" ]
        [ -z "${JAVA_TOOL_OPTIONS:-}" ]
        [ -z "${TEST_VALUE:-}" ]
        /bin/cat > captured-args
        """
        try ExclusiveFile(java).publish(Data(child.utf8),executable:true)
        let script = root.appendingPathComponent("Play.command")
        let folder = LaunchCommand.absolutePath(version)
        let marker = "${auth_access_token}"
        let scratch = "/private/tmp/nonexistent-play-fixture"
        let args = ["-XstartOnFirstThread","-Djava.library.path="+scratch+"/java","-cp",LaunchCommand.absolutePath(jar),
                    "net.minecraft.client.main.Main","--username","Player","--uuid",String(repeating:"0",count:32),
                    "--accessToken",marker,"--gameDir",folder,"--demo","--disableMultiplayer","--disableChat"]
        func fixture(_ values:[String])->LaunchPlan {
            LaunchPlan(java:LaunchCommand.absolutePath(java),workingDirectory:folder,scratch:scratch,arguments:values)
        }
        try await reject("真实访问令牌"){_ = try LaunchScript.render(plan:fixture(args.map{$0 == marker ? "private":$0}),manifest:manifest)}
        try await reject("外部组件"){_ = try LaunchScript.render(plan:fixture(["-javaagent:/fake"]+args),manifest:manifest)}
        var legacy = fixture(args)
        legacy.legacyJava8 = true
        try await reject("Java 8 原生库依赖"){_ = try LaunchScript.render(plan:legacy,manifest:manifest)}
        try check(try GameWindowBridge.apply(legacy,title:"窗口",maximize:false).legacyJava8 == true,
                  "窗口适配保留旧版引导信息")
        let rendered = try LaunchScript.render(plan:fixture(args),manifest:manifest)
        let text = String(decoding:rendered,as:UTF8.self)
        try check(!text.contains(marker) && !text.contains(scratch),"导出不包含会话或启动时临时目录")
        let destination = try ExclusiveFile(script)
        try destination.publish(rendered,executable:true)
        try await reject("已有目标"){try destination.publish(rendered,executable:true)}
        func invoke() throws -> Int32 {
            let child = Process()
            child.executableURL = script
            child.currentDirectoryURL = root
            child.environment = ["HOME":root.path,"JAVA_TOOL_OPTIONS":"blocked","TEST_VALUE":"blocked"]
            child.standardOutput = FileHandle.nullDevice
            child.standardError = FileHandle.nullDevice
            try child.run()
            child.waitUntilExit()
            return child.terminationStatus
        }
        try check(try invoke() == 0,"独立试玩脚本应正常启动测试子进程")
        let output = version.appendingPathComponent("captured-args")
        let input = try String(contentsOf:output,encoding:.utf8)
        try check(input.contains("\"--accessToken\"\n\"0\"") && input.contains(folder) &&
                  input.contains("/private/tmp/pcllf-demo.") && !fm.fileExists(atPath:root.appendingPathComponent("SHOULD_NOT_EXIST").path),
                  "带单引号、空格与 shell 标记的路径应以字面值传递")
        try fm.removeItem(at:output)
        try Data("changed".utf8).write(to:jar)
        try check(try invoke() != 0 && !fm.fileExists(atPath:output.path),"改动启动包后拒绝执行子进程")
        print("PASS local image thumbnail, script demo-only pipe, quoting, independent execution, file pins and no overwrite")
    }

    private static func checkPersonalOptions(_ store:WorkbenchStore,source:Instance,target:Instance) async throws {
        let storage = store.storage
        let root = store.root
        let fm = FileManager.default
        for item in [source,target] {
            let folder = store.folder(item.id)
            try fm.createDirectory(at:folder,withIntermediateDirectories:true)
            let profile = try JSONSerialization.data(withJSONObject:["id":item.id,"clientVersion":"1.21.1"])
            try profile.write(to:folder.appendingPathComponent(item.id+".json"))
        }
        let shared = root.appendingPathComponent("options.txt")
        let privateFile = store.folder(target.id).appendingPathComponent("options.txt")
        try Data("version:3955\nfov:0.5\nkey_key.chat:key.keyboard.j\nbobView:true\n".utf8).write(to:shared)
        let original = "version:3955\nfov:0\nkey_key.chat:key.keyboard.t\nbobView:false\n"
        try Data(original.utf8).write(to:privateFile)
        var options = store.settings
        let targetKey = options.instanceKey(target.id,in:root)
        options.overrides[targetKey] = InstanceSettings(independentOptions:true)
        options.personalSync = true
        options.personalKeys = ["fov","key_key.chat"]
        var importRequest = options.personalRequest(source.id,root:root,storage:storage)
        let preview:PersonalOptionsPlan = try await Core.call(.personalOptions,importRequest)
        try check(preview.hasFile && preview.categories.contains("按键控制 · 按键绑定"),"全局模板预览与分类")
        importRequest["action"] = "import"
        importRequest["confirmed"] = true
        importRequest["stamp"] = preview.stamp
        let imported:PersonalOptionsPlan = try await Core.call(.personalOptions,importRequest)
        try check(imported.source == source.id && imported.rows.filter{$0.saved != nil}.count == 2,"按选择导入模板")
        let excluded = try await PersonalSyncRun.prepare(item:target,selection:options,root:root,storage:storage)
        try check(excluded == nil && (try String(contentsOf:privateFile,encoding:.utf8)) == original,"版本排除")
        options.overrides[targetKey] = nil
        options.personalWriteBack = true
        guard let run = try await PersonalSyncRun.prepare(item:target,selection:options,root:root,storage:storage) else {
            throw WorkbenchError("没有返回游戏个人设置会话")
        }
        let text = try String(contentsOf:privateFile,encoding:.utf8)
        try check(text.contains("key.keyboard.j") && text.contains("bobView:false"),"应用所选键，保留排除项")
        try Data(text.replacingOccurrences(of:"keyboard.j",with:"keyboard.y").utf8).write(to:privateFile)
        _ = try await run.capture()
        let status:PersonalOptionsPlan = try await Core.call(.personalOptions,options.personalRequest(nil,root:root,storage:storage))
        try check(status.rows.first(where:{$0.id == "key_key.chat"})?.savedLabel == "Y" && status.conflicts.isEmpty,
                  "跨进程回写到全局")
        guard let fov = status.rows.first(where:{$0.id == "fov"}) else {throw WorkbenchError("未列出视场角")}
        try check(fov.slider("90") == 60 && fov.value(60) == "90" && fov.label(60) == "90°","滑块与角度换算")
        print("PASS Swift personal profile IPC, local exclusions, game-start merge, selective writeback and slider units")
    }

    private static func checkJava(_ storage:ProfileStorage) async throws {
        let manager = FileManager.default
        let relative = "java-21-"+String(repeating:"a",count:40)+"/jre.bundle/Contents/Home"
        let home = storage.runtime.appendingPathComponent(relative)
        let java = home.appendingPathComponent("bin/java")
        try manager.createDirectory(at:java.deletingLastPathComponent(),withIntermediateDirectories:true)
        let header = Data([0xcf,0xfa,0xed,0xfe,12,0,0,1,0,0,0,0,2]+Array(repeating:0,count:19))
        try header.write(to:java)
        try manager.setAttributes([.posixPermissions:0o700],ofItemAtPath:java.path)
        try Data("JAVA_VERSION=\"21.0.2\"\nOS_ARCH=\"aarch64\"\n".utf8).write(to:home.appendingPathComponent("release"))
        let runtime:Runtime = try await Core.call(.runtime,["action":"inspect","path":home.path])
        let other = Runtime(path:"/other/bin/java",version:"17.0.1",major:17)
        let intel = Runtime(path:"/intel/bin/java",version:"21.0.1",major:21,architecture:"x64")
        try check(runtime.native && runtime.kindLabel == "JRE" && runtime.managed(in:storage.runtime) &&
                  !other.managed(in:storage.runtime) && !intel.native,"识别运行时、包类型和架构")
        var options = Preferences()
        options.registerJava(runtime,makeDefault:true)
        options.registerJava(intel,makeDefault:true)
        options.overrides["sample"] = InstanceSettings(java:runtime.path,memory:4096)
        options.moveJava(runtime,by:-1,available:[other,intel,runtime])
        try check(options.defaultJava == runtime.path && options.javaPriority == [runtime.path,other.path],"自动优先级仅列可用架构")
        options.removeJava(runtime.path,uninstalled:false)
        var input:Parameters = [:]
        options.attachJava(to:&input)
        try check(options.defaultJava.isEmpty && options.overrides["sample"]?.java == nil &&
                  options.overrides["sample"]?.memory == 4096 && input["javaHidden"] as? [String] == [runtime.path] &&
                  manager.fileExists(atPath:java.path),"仅移除列表项并解除绑定")
        options.registerJava(runtime,makeDefault:true)
        try check(options.javaHidden?.isEmpty == true,"重新导入后恢复显示")
        let inspect:JavaRemoval = try await Core.call(.runtime,[
            "root":storage.runtime.path,"action":"removal","path":runtime.path,"stamp":runtime.stamp ?? ""])
        let confirmed = try inspect.target(runtime,root:storage.runtime)
        try manager.moveItem(at:confirmed,to:storage.runtime.appendingPathComponent("moved"))
        try manager.createDirectory(at:confirmed,withIntermediateDirectories:true)
        try await reject("卸载前目录已更换"){_ = try inspect.target(runtime,root:storage.runtime)}
        options.removeJava(runtime.path,uninstalled:true)
        try check(options.javaImports == [intel.path],"卸载后移除导入记录")
        var query = JavaQuery()
        try check(query.valid && query.mojang,"Mojang 过滤条件")
        query.architecture = "x64"
        try check(!query.mojang,"不向 Intel 用户提供 ARM64 包")
        query.architecture = "arm64"
        query.packageType = "jdk"
        try check(!query.mojang,"JDK 筛选排除 JRE")
        print("PASS Java import, priority, list-only removal, binding cleanup, package filters and stale uninstall refusal")
    }

    private static func reject(_ name:String,_ body:() async throws -> Void) async throws {
        do {try await body()} catch is WorkbenchError {return}
        throw WorkbenchError("应拦截 "+name)
    }
    private static func checkApprovals(_ store:WorkbenchStore,item:Instance) async throws {
        let fm = FileManager.default
        let root = store.root
        let version = store.folder(item.id)
        try fm.createDirectory(at:version,withIntermediateDirectories:true)
        let global = try LaunchApprovalStore(storage:store.storage,root:root,instance:nil)
        let local = try LaunchApprovalStore(storage:store.storage,root:root,instance:item.id)
        defer {
            try? local.saveConfirmed(LaunchFields())
            try? global.saveConfirmed(LaunchFields())
        }
        let settings = LaunchFields(title:"{name} · {version}",information:"自定义构建",jvm:#"-Dtest.one="two words" -Xms512m"#,
                                    game:"--checkGlErrors",collector:.g1)
        var choice = LaunchFields(server:"example.org：25565",jvm:#"-Dtest.version="{name} / {version}""#,collector:.zgc)
        try global.saveConfirmed(settings)
        try local.saveConfirmed(choice)
        try check(!String(decoding:try JSONEncoder().encode(store.settings),as:UTF8.self).contains("test.version"),
                  "敏感启动字段不得进入可导出的偏好")
        let plan = try AdvancedLaunch.read(item:item,selection:store.settings,root:root,storage:store.storage)
        try await plan.validateEditor()
        try check(plan.windowTitle == "本地 · 1.21.1" && plan.fields.collector == .zgc && plan.fields.game == "--checkGlErrors",
                  "全局与实例设置继承")
        var request:Parameters = [:]
        try plan.attach(to:&request,server:nil,world:nil)
        let additional = request["advanced"] as? Parameters
        try check(additional?["jvm"] as? [String] == ["-Dtest.version=本地 / 1.21.1"] &&
                  request["server"] as? String == "example.org:25565","替换标记与全角地址")
        for (server,world) in [("localhost",nil),(nil,"world")] as [(String?,String?)] {
            var direct:Parameters = [:]
            try plan.attach(to:&direct,server:server,world:world)
            try check(direct["server"] == nil,"手动直连和单人游戏优先于自动进入")
        }
        try check(try LaunchText.arguments(settings.jvm) == ["-Dtest.one=two words","-Xms512m"],"保留字符串内空格")
        try await reject("缺少引号") {_ = try LaunchText.arguments("\"missing")}
        try await reject("凭据误填") {_ = try LaunchText.arguments("--accessToken hidden")}
        try await reject("未知标记") {_ = try LaunchText.substitute("{secret}",with:[:])}
        choice.jvm = "-javaagent:foreign.jar"
        try await reject("未经授权的代理") {
            let unsafe = try AdvancedLaunch(item:item,selection:store.settings,root:root,global:settings,local:choice)
            try await unsafe.validateEditor()
        }
        let renamed = store.folder("新版本名")
        try fm.moveItem(at:version,to:renamed)
        let same = try LaunchApprovalStore(storage:store.storage,root:root,instance:renamed.lastPathComponent)
        try check(local == same,"改名后实例仍可使用原先的授权")
        try fm.createDirectory(at:version,withIntermediateDirectories:false)
        let replacement = try LaunchApprovalStore(storage:store.storage,root:root,instance:item.id)
        try check(try replacement.read() == LaunchFields(),"同名新目录不能继承授权")
        print("PASS personal launch approval scope, inherited settings, placeholders, protected account options and server precedence")
        try await checkCommands(storage:store.storage)
    }

    private static func checkCommands(storage:ProfileStorage) async throws {
        let root = storage.defaultRoot
        func tool(_ path:String) throws -> LaunchCommand {
            try LaunchCommand(selecting:URL(fileURLWithPath:path),root:root)
        }
        var command = try tool("/usr/bin/touch")
        command.arguments = #""待验证 文件""#
        try await command.run(root:root,markers:[:])
        try check(FileManager.default.fileExists(atPath:root.appendingPathComponent("待验证 文件").path),"命令工作目录与等待完成")
        command.arguments = #""后台文件""#
        command.wait = false
        try await command.run(root:root,markers:[:])
        let background = root.appendingPathComponent("后台文件")
        for _ in 0..<40 {
            if FileManager.default.fileExists(atPath:background.path) {break}
            try await Task.sleep(for:.milliseconds(50))
        }
        try check(FileManager.default.fileExists(atPath:background.path),"命令后台执行")
        try await reject("启动命令失败") {try await tool("/usr/bin/false").run(root:root,markers:[:])}
        try await reject("解释器") {_ = try tool("/bin/sh")}
        let imported = root.appendingPathComponent("untrusted")
        try FileManager.default.copyItem(at:URL(fileURLWithPath:"/usr/bin/true"),to:imported)
        try await reject("来自游戏文件夹的程序") {_ = try tool(imported.path)}
        let selected = storage.directory.appendingPathComponent("tool")
        try FileManager.default.moveItem(at:imported,to:selected)
        let confirmed = try tool(selected.path)
        try FileManager.default.removeItem(at:selected)
        try FileManager.default.copyItem(at:URL(fileURLWithPath:"/usr/bin/false"),to:selected)
        try await reject("已替换的程序") {try confirmed.checkIdentity(root:root)}
        var waiting = try tool("/bin/sleep")
        waiting.arguments = "4"
        let running = Task {try await waiting.run(root:root,markers:[:])}
        try await Task.sleep(for:.milliseconds(160))
        running.cancel()
        do {try await running.value;throw WorkbenchError("取消未终止等待")}
        catch is CancellationError {}
        print("PASS direct pre-launch command execution, no-wait, exit errors, cancellation and changed executable refusal")
    }

    private static func checkWindows() async throws {
        let window = NSWindow(contentRect:NSRect(x:-18000,y:-18000,width:410,height:289),
                              styleMask:[.titled,.resizable,.closable],backing:.buffered,defer:false)
        let utility = NSWindow(contentRect:NSRect(x:-18000,y:-18000,width:390,height:250),
                               styleMask:[.titled,.closable],backing:.buffered,defer:false)
        for item in [window,utility] {
            item.isReleasedWhenClosed = false
            item.alphaValue = 0.01
            item.animationBehavior = .none
            item.orderBack(nil)
        }
        defer {window.close();utility.close()}
        window.title = "Minecraft 1.21.1"
        utility.title = "Minecraft Launcher"
        var prefs = Preferences()
        prefs.gameWindowSize = "launcher"
        try check(prefs.launchSize(for:window) == window.contentView?.bounds.size,"沿用窗口尺寸")
        prefs.gameWindowSize = "custom"
        prefs.width = 1111
        prefs.height = 777
        try check(prefs.launchSize(for:nil) == CGSize(width:1111,height:777),"自定义尺寸")
        prefs.launcherVisibility = "hide"
        prefs.gameWindowChanged(running:true,launcher:utility)
        try check(!utility.isVisible,"游戏启动后隐藏")
        prefs.gameWindowChanged(running:false,launcher:utility)
        try check(utility.isVisible,"游戏结束后恢复窗口")
        let library = Package.resources.appendingPathComponent("GameWindow.dylib")
        guard let handle = dlopen(library.path,RTLD_NOW | RTLD_LOCAL | RTLD_NODELETE),
              let onLoad = dlsym(handle,"Agent_OnLoad"),let unload = dlsym(handle,"Agent_OnUnload") else {
            throw WorkbenchError("测试应用未打包内置游戏窗口组件")
        }
        typealias Load = @convention(c) (UnsafeRawPointer?,UnsafePointer<CChar>?,UnsafeRawPointer?) -> Int32
        typealias Unload = @convention(c) (UnsafeRawPointer?) -> Void
        let start = unsafeBitCast(onLoad,to:Load.self)
        let stop = unsafeBitCast(unload,to:Unload.self)
        defer {stop(nil);dlclose(handle)}
        try check(start(nil,"2,invalid",nil) != 0,"拒绝未知模式")
        let newTitle = "测试游戏 · 旅途"
        try check(start(nil,try GameWindowBridge.options(title:newTitle,maximize:true),nil) == 0,"加载内置窗口组件")
        try await Task.sleep(for:.milliseconds(850))
        try check(window.title == newTitle && utility.title == "Minecraft Launcher","仅修改游戏窗口标题")
        try check(window.isZoomed,"首次显示时最大化")
        window.zoom(nil)
        window.title = "Minecraft Updated"
        try await Task.sleep(for:.milliseconds(850))
        try check(window.title == newTitle && !window.isZoomed,"保持标题，尊重用户手动还原窗口")
        print("PASS AppKit hide and restore, title, native zoom and manual unzoom")
    }
}
