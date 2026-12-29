// SPDX-License-Identifier: MPL-2.0
import Foundation

@MainActor enum LocalTests {
    private static func check(_ ok: Bool, _ message: String) throws {
        if !ok { throw WorkbenchError("本地资源与按键测试失败，" + message) }
    }

    private static func archive(_ directory: URL, name: String, content: String) throws -> URL {
        let zip = Process()
        zip.currentDirectoryURL = directory
        zip.executableURL = URL(fileURLWithPath: "/usr/bin/zip")
        zip.arguments = ["-q", "-X", "-r", name, content]
        try zip.run()
        zip.waitUntilExit()
        try check(zip.terminationStatus == 0, "生成资源包")
        return directory.appendingPathComponent(name)
    }

    static func run(_ directory: URL) async throws {
        let fm = FileManager.default
        let root = directory.appendingPathComponent("本地资源 " + UUID().uuidString)
        let instance = root.appendingPathComponent("versions/Local")
        try fm.createDirectory(at: instance, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: root) }
        let profile = #"{"id":"Local","clientVersion":"1.21.1","libraries":[]}"#
        try Data(profile.utf8).write(to: instance.appendingPathComponent("Local.json"))

        func request(_ kind: String = "packs", _ fields: Parameters = [:]) -> Parameters {
            fields.merging(["root": root.path, "id": "Local", "kind": kind]) { _, value in value }
        }
        func reject(_ operation: Operation, _ fields: Parameters, _ message: String) async throws {
            do {
                let _: PublishedFile = try await Core.call(operation, fields)
            } catch is WorkbenchError { return }
            throw WorkbenchError("本应拒绝" + message)
        }
        func install(_ kind: String, file: URL) async throws {
            let saved: PublishedFile = try await Core.call(.localImport, request(kind, ["source": file.path]))
            try check(saved.id == file.lastPathComponent, "导入名称")
        }

        let packMeta = #"{"pack":{"description":"像素 树林","pack_format":34}}"#
        try Data(packMeta.utf8).write(to: root.appendingPathComponent("pack.mcmeta"))
        let pack = try archive(root, name: "树叶 光影.zip", content: "pack.mcmeta")
        try await install("packs", file: pack)
        let items: LocalInventory = try await Core.call(.localResources, request())
        guard let entry = items.items.first else { throw WorkbenchError("资源包扫描为空") }
        try check(items.items.count == 1 && entry.detail.contains("像素 树林") && entry.detail.contains("34"), "资源包元数据")
        let show = request("packs", ["file": entry.id, "stamp": entry.stamp])
        let selection: LocalPath = try await Core.call(.localFolder, show)
        let batch = request("packs", ["files": [["file": entry.id, "stamp": entry.stamp]]])
        let selected: LocalSelection = try await Core.call(.localFolder, batch)
        try check(selected.paths == [selection.path], "批量定位")
        try check(try Data(contentsOf: URL(fileURLWithPath: selection.path)) == Data(contentsOf: pack), "访达选中资源")
        try await reject(.localImport, request("packs", ["source": pack.path]), "覆盖同名文件")
        try await reject(.localImport, request("shaders", ["source": pack.path]), "将资源包导入光影目录")
        try Data([1]).write(to: URL(fileURLWithPath: selection.path))
        try await reject(.localFolder, show, "操作已变化的文件")
        try await reject(.localFolder, batch, "批量操作已变化的文件")

        let shader = root.appendingPathComponent("shaders")
        try fm.createDirectory(at: shader, withIntermediateDirectories: false)
        try Data("shader".utf8).write(to: shader.appendingPathComponent("gbuffers_basic.fsh"))
        let shaderZip = try archive(root, name: "shader.zip", content: "shaders")
        try await install("shaders", file: shaderZip)
        let shaderFiles = try fm.contentsOfDirectory(atPath: instance.appendingPathComponent("shaderpacks").path)
        try check(shaderFiles == ["shader.zip"], "无残留临时文件")
        let shot = root.appendingPathComponent("screen.png")
        try Data("invalid".utf8).write(to: shot)
        try await reject(.localImport, request("screenshots", ["source": shot.path]), "错误图片类型")
        let png = Data(base64Encoded:"iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a83sAAAAASUVORK5CYII=")!
        try png.write(to: shot)
        try await install("screenshots", file: shot)
        let images: LocalInventory = try await Core.call(.localResources, request("screenshots"))
        try check(images.items.first?.id == "screen.png", "读取截图")
        let link = root.appendingPathComponent("link.png")
        try fm.createSymbolicLink(at: link, withDestinationURL: shot)
        try await reject(.localImport, request("screenshots", ["source": link.path]), "导入链接")
        let schematic = root.appendingPathComponent("建筑.schem")
        try Data("invalid".utf8).write(to: schematic)
        try await reject(.localImport, request("schematics", ["source": schematic.path]), "不受支持的投影编码")
        try Data([10, 0, 0, 0]).write(to: schematic)
        try await install("schematics", file: schematic)
        let outside = instance.appendingPathComponent("screenshots")
        try fm.moveItem(at: outside, to: root.appendingPathComponent("old"))
        try fm.createSymbolicLink(at: outside, withDestinationURL: root)
        try await reject(.localImport, request("screenshots", ["source": shot.path]), "目标目录链接")

        let missing: LocalBindings = try await Core.call(.bindings, request())
        try check(missing.stamp == nil && !missing.rows.isEmpty && !missing.note.isEmpty, "无设置时展示只读默认键位")
        let options = instance.appendingPathComponent("options.txt")
        let original = Data("\u{feff}lang:zh_cn\r\nkey_key.forward:key.keyboard.w\r\nkey_key.chat:key.keyboard.t\r\n".utf8)
        try original.write(to: options)
        let keys: LocalBindings = try await Core.call(.bindings, request())
        guard let stamp = keys.stamp else { throw WorkbenchError("按键配置无版本") }
        try check(keys.note.isEmpty && keys.rows.first?.display == "W", "显示按键")
        var edit = request("keys", ["key": "key_key.forward", "value": "key.keyboard.t", "stamp": stamp])
        let proposal: LocalKeyResult = try await Core.call(.bindKey, edit)
        try check(!proposal.applied && proposal.conflicts.count == 1, "按键冲突预检")
        edit["commit"] = true
        try await reject(.bindKey, edit, "未确认冲突")
        try check(try Data(contentsOf: options) == original, "预检不写入")
        edit["allowConflict"] = true
        let saved: LocalKeyResult = try await Core.call(.bindKey, edit)
        try check(saved.applied && saved.display == "T", "应用按键")
        let revised = try String(contentsOf: options, encoding: .utf8)
        try check(revised.contains("key_key.forward:key.keyboard.t\r\n"), "保留换行符")
        try check(try Data(contentsOf: instance.appendingPathComponent("options.txt.pcl-backup")) == original, "自动备份按键")
        try await reject(.bindKey, edit, "过期按键写入")
        let reloaded: LocalBindings = try await Core.call(.bindings, request())
        try check(reloaded.rows.first?.shared == 2, "保存后同键计数")
        edit["stamp"] = reloaded.stamp
        edit["value"] = "key.keyboard.w\nfullscreen:true"
        try await reject(.bindKey, edit, "无效按键格式")
        let other = root.appendingPathComponent("versions/Other")
        try fm.createDirectory(at: other, withIntermediateDirectories: false)
        try Data(profile.replacingOccurrences(of: "Local", with: "Other").utf8)
            .write(to: other.appendingPathComponent("Other.json"))
        let target = other.appendingPathComponent("options.txt")
        let before = "key_key.forward:key.keyboard.w\r\nkey_key.chat:key.keyboard.r\r\nlang:en_us\r\nkey_custom:example\r\n"
        try Data(before.utf8).write(to: target)
        var sync = request("keys", ["source": "Local", "target": "Other"])
        let preview: LocalSyncPlan = try await Core.call(.syncOptions, sync)
        try check(!preview.applied && preview.rows.count == 2 && Data(before.utf8) == (try Data(contentsOf: target)), "仅预览配置差异")
        sync["stamp"] = preview.stamp
        sync["commit"] = true
        sync["keys"] = ["lang"]
        try await reject(.syncOptions, sync, "复制非同步范围的游戏设置")
        sync["keys"] = ["key_key.forward"]
        let applied: LocalSyncPlan = try await Core.call(.syncOptions, sync)
        try check(applied.applied && applied.rows.count == 1, "仅同步选中的键")
        try check(try Data(contentsOf: target) == Data(before.replacingOccurrences(of: "keyboard.w", with: "keyboard.t").utf8), "保留非选中按键及其他配置")
        try check(try Data(contentsOf: other.appendingPathComponent("options.txt.pcl-backup")) == Data(before.utf8), "同步前备份")
        try await reject(.syncOptions, sync, "过期差异预览")
        try fm.removeItem(at: target)
        try fm.createSymbolicLink(at: target, withDestinationURL: options)
        sync["commit"] = false
        try await reject(.syncOptions, sync, "链接形式的配置")
        print("PASS settings transfer preview, selected keys, backup, stale and linked files")
        print("PASS local packs, shaders, screenshots, schematics and conflict-aware keybinding edits")
    }
}
