// SPDX-License-Identifier: MPL-2.0
import Foundation

struct AdvancedLaunch {
    let root:URL
    let versionFolder:URL
    let gameFolder:URL
    let windowTitle:String
    let fields:LaunchFields
    let mode:WindowSize
    let commands:[LaunchCommand]
    private let markers:[String:String]

    @MainActor static func read(item:Instance,selection:Preferences,root:URL,storage:ProfileStorage) throws -> Self {
        let global = try LaunchApprovalStore(storage:storage,root:root,instance:nil).read()
        let local = try LaunchApprovalStore(storage:storage,root:root,instance:item.id).read()
        return try Self(item:item,selection:selection,root:root,global:global,local:local)
    }

    init(item:Instance,selection:Preferences,root:URL,global:LaunchFields,local:LaunchFields) throws {
        self.root = root
        mode = selection.launchSize
        let isShared = selection.overrides[selection.instanceKey(item.id,in:root)]?.shared == true
        versionFolder = root.appendingPathComponent("versions").appendingPathComponent(item.id)
        gameFolder = isShared ? root:versionFolder
        fields = try local.inheriting(global).validated()
        // LF runs the global command first and the instance command second.
        commands = [global.command,local.command].compactMap{$0}
        let now = Date()
        let date = DateFormatter()
        date.locale = Locale(identifier:"en_US_POSIX")
        date.dateFormat = "yyyy/M/d"
        let today = date.string(from:now)
        date.dateFormat = "HH:mm:ss"
        let libraries = root.appendingPathComponent("libraries").path
        func loader(_ name:String)->String {
            item.loader.hasPrefix(name+" ") ? String(item.loader.dropFirst(name.count+1)):""
        }
        markers = [
            "{name}":item.id, "{version}":item.version, "{minecraft}":root.path,
            "{version_path}":versionFolder.path, "{verpath}":versionFolder.path,
            "{version_indie}":gameFolder.path, "{verindie}":gameFolder.path,
            "{pcl_version}":Package.version, "{date}":today, "{time}":date.string(from:now),
            "{forge}":loader("Forge"), "{fabric}":loader("Fabric"), "{neoforge}":loader("NeoForge"),
            "${version_name}":item.id, "${game_directory}":gameFolder.path,
            "${library_directory}":libraries, "${libraries_directory}":libraries,
            "${assets_root}":root.appendingPathComponent("assets").path,
            "${launcher_name}":"PCL-Living-Fork", "${launcher_version}":Package.version
        ]
        windowTitle = try LaunchText.substitute(fields.title,with:markers)
        try LaunchText.check(windowTitle)
        _ = try GameWindowBridge.options(title:windowTitle,maximize:mode == .maximized)
    }

    private func payload(scratch:String) throws -> Parameters {
        var variables = markers
        variables["${natives_directory}"] = scratch
        func values(_ text:String) throws -> [String] {
            try LaunchText.arguments(text).map {raw in
                let value = try LaunchText.substitute(raw,with:variables)
                if !raw.hasPrefix("-") && value.hasPrefix("-") {
                    throw WorkbenchError("替换标记不能引入新的命令行开关。")
                }
                return value
            }
        }
        return ["confirmed":true,"jvm":try values(fields.jvm),"game":try values(fields.game),
                "information":try LaunchText.substitute(fields.information,with:markers),
                "collector":(fields.collector ?? .system).rawValue,"fullscreen":mode == .fullscreen]
    }

    func validateEditor() async throws {
        struct Validation:Decodable {let valid:Bool}
        let reply:Validation = try await Core.call(.launchOptions,try payload(scratch:"/tmp"))
        guard reply.valid else {throw WorkbenchError("请检查高级启动选项。")}
        if !fields.server.isEmpty {
            let _:ServerAddress = try await Core.call(.server,["address":fields.server])
        }
        for command in commands {
            var directory = markers
            directory["{java}"] = "/bin"
            _ = try command.values(directory)
            try command.checkIdentity(root:root)
        }
    }

    func attach(to parameters:inout Parameters,server:String?,world:String?) throws {
        if !fields.jvm.isEmpty || !fields.game.isEmpty || !fields.information.isEmpty ||
            fields.collector != nil || mode == .fullscreen {
            parameters["advanced"] = try payload(scratch:parameters["scratch"] as? String ?? "")
        }
        // A manual server or single-player Quick Play always takes precedence.
        if server == nil,world == nil,!fields.server.isEmpty {parameters["server"] = fields.server}
    }

    func prepare(_ verified:LaunchPlan) async throws -> LaunchPlan {
        guard LaunchCommand.absolutePath(gameFolder) == LaunchCommand.absolutePath(URL(fileURLWithPath:verified.workingDirectory)) else {
            throw WorkbenchError("启动计划与所选游戏目录不一致。请重新扫描。")
        }
        let plan = try GameWindowBridge.apply(verified,title:windowTitle,maximize:mode == .maximized)
        var variables = markers
        variables["{java}"] = URL(fileURLWithPath:verified.java).deletingLastPathComponent().path
        for command in commands {
            try Task.checkCancellation()
            try await command.run(root:root,markers:variables)
        }
        return plan
    }
}
