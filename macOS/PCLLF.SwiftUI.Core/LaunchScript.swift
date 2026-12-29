// SPDX-License-Identifier: MPL-2.0
import AppKit
import CryptoKit
import Darwin
import UniformTypeIdentifiers

// This export is deliberately independent of the signed-in account. Generate
// a fresh demo-only plan, never copy the original player's live invocation.
enum LaunchScript {
    private static func quoted(_ value:String)->String {
        "'"+value.replacingOccurrences(of:"'",with:"'\\''")+"'"
    }
    private static func digest(_ path:String) throws -> String {
        guard path.hasPrefix("/"),!path.contains("\\"),path.rangeOfCharacter(from:.controlCharacters) == nil else {
            throw WorkbenchError("此文件路径不能安全写入脚本。")
        }
        let fd = open(path,O_RDONLY | O_NOFOLLOW_ANY | O_CLOEXEC | O_NONBLOCK)
        guard fd >= 0 else {throw WorkbenchError("启动文件已移走或包含链接，请修复后重新导出。")}
        let file = FileHandle(fileDescriptor:fd,closeOnDealloc:true)
        defer {try? file.close()}
        var info = stat()
        guard fstat(fd,&info) == 0,info.st_mode & S_IFMT == S_IFREG,info.st_size > 0 else {
            throw WorkbenchError("启动包中存在无法校验的文件。")
        }
        var hash = SHA256()
        var count = 0
        while let bytes = try file.read(upToCount:131072),!bytes.isEmpty {
            try Task.checkCancellation()
            count += bytes.count
            guard count <= info.st_size else {throw WorkbenchError("启动文件在校验期间已变化。")}
            hash.update(data:bytes)
        }
        guard count == info.st_size else {throw WorkbenchError("启动文件在校验期间已变化。")}
        return hash.finalize().map{String(format:"%02x",$0)}.joined()
    }

    static func render(plan:LaunchPlan,manifest:URL) throws -> Data {
        if plan.legacyJava8 == true {
            throw WorkbenchError("此版本需要启动器解压原生库并通过 Java 8 引导程序启动，无法独立导出脚本。")
        }
        let args = plan.arguments
        let rejected = WorkbenchError("只可导出不包含登录信息和外部组件的本机试玩计划。")
        func value(_ option:String) throws -> String {
            let positions = args.indices.filter{args[$0] == option || args[$0].hasPrefix(option+"=")}
            guard positions.count == 1,let index = positions.first,args[index] == option,
                  args.indices.contains(index+1) else {throw rejected}
            return args[index+1]
        }
        guard try value("--username") == "Player",try value("--uuid") == String(repeating:"0",count:32),
              try value("--accessToken") == "${auth_access_token}",try value("--gameDir") == plan.workingDirectory,
              args.contains("--demo"),args.contains("--disableMultiplayer"),args.contains("--disableChat"),
              !args.contains(where:{$0.hasPrefix("-javaagent") || $0.hasPrefix("-agent") || $0.hasPrefix("-Dauthlib") ||
                  $0.hasPrefix("--server") || $0.hasPrefix("--quickPlay") || $0.hasPrefix("@")}) else {throw rejected}
        for option in ["--clientId","--xuid"] where args.contains(option) {
            guard try value(option) == "0" else {throw rejected}
        }
        let java = URL(fileURLWithPath:plan.java)
        let native = LaunchCommand.absolutePath(URL(fileURLWithPath:plan.scratch))
        let home = java.deletingLastPathComponent().deletingLastPathComponent()
        let version = manifest.deletingLastPathComponent()
        let root = LaunchCommand.absolutePath(version.deletingLastPathComponent().deletingLastPathComponent())
        let library = root+"/libraries/"
        let versions = root+"/versions/"
        guard native.count > 8,java.lastPathComponent == "java",
              plan.workingDirectory == root || plan.workingDirectory == LaunchCommand.absolutePath(version) else {throw rejected}
        let classpath = try value("-cp").components(separatedBy:":")
        guard !classpath.isEmpty,classpath.count <= 4097,classpath.allSatisfy({path in
            (path.hasPrefix(library) || path.hasPrefix(versions)) && !path.contains("/../") && path.hasSuffix(".jar")
        }) else {throw rejected}
        var files = [plan.java,LaunchCommand.absolutePath(manifest)]+classpath
        for flag in args where flag.hasPrefix("-Dlog4j.configurationFile=") {
            let file = String(flag.dropFirst("-Dlog4j.configurationFile=".count))
            guard file.hasPrefix(root+"/assets/log_configs/"),!file.contains("/../") else {throw rejected}
            files.append(file)
        }
        let hashes = try files.map{try digest($0)+" *"+$0}.joined(separator:"\n")
        // A single-quoted here-document is literal even when filenames contain
        // shell substitutions. The only variable expanded in argv is our
        // randomly allocated scratch directory, never a user-supplied word.
        let marker = "__PCL_TEMP_"+UUID().uuidString+"__"
        let values = args.map{$0.replacingOccurrences(of:native,with:marker)}
        let data = try GameProcess.arguments(values,token:"0")
        let rows = String(decoding:data,as:UTF8.self).split(separator:"\n").map {entry in
            let word = String(entry).components(separatedBy:marker).map(quoted).joined(separator:"\"$work\"")
            return "    printf '%s\\n' "+word
        }.joined(separator:"\n")
        let script = """
        #!/bin/sh
        # PCL Living Fork · 本机试玩，路径或启动文件变化后请重新导出。
        set -eu
        umask 077
        unset CDPATH ENV BASH_ENV JAVA_TOOL_OPTIONS JDK_JAVA_OPTIONS _JAVA_OPTIONS CLASSPATH
        if ! /usr/bin/env -i PATH=/usr/bin:/bin /usr/bin/shasum -a 256 --check --strict --status <<'PCLLF_FILES'
        \(hashes)
        PCLLF_FILES
        then
            printf '%s\\n' 'Java 或游戏文件已变化，请通过 PCL 重新导出。' >&2
            exit 1
        fi
        cd \(quoted(plan.workingDirectory))
        work=$(/usr/bin/mktemp -d /private/tmp/pcllf-demo.XXXXXXXX)
        readonly work
        trap '/bin/rm -rf -- "$work"' EXIT
        trap 'exit 130' HUP INT TERM
        /bin/mkdir "$work/java" "$work/jna" "$work/lwjgl" "$work/netty"
        {
        \(rows)
        } | /usr/bin/env -i PATH=/usr/bin:/bin:/usr/sbin:/sbin LANG=en_US.UTF-8 LC_CTYPE=en_US.UTF-8 HOME="$HOME" USER="${USER:-}" LOGNAME="${LOGNAME:-}" TMPDIR="$work/" JAVA_HOME=\(quoted(home.path)) \(quoted(plan.java)) @/dev/stdin

        """
        return Data(script.utf8)
    }
}

extension WorkbenchStore {
    func exportLaunchScript(_ item:Instance,scope:InstanceRevision) {
        guard item.ready,scope.canWrite(self) else {return}
        let panel = NSSavePanel()
        panel.title = NativeText.localized("导出本机启动脚本")
        panel.nameFieldStringValue = item.id+".command"
        panel.allowedContentTypes = [UTType(filenameExtension:"command") ?? .shellScript,.shellScript]
        panel.message = NativeText.localized("仅导出本机试玩启动参数，保留已选 Java、窗口尺寸和内存。不包含登录信息、直连地址、外部命令和手动附加参数。")
        guard panel.runModal() == .OK,let url = panel.url,scope.canWrite(self) else {return}
        do {
            guard ["command","sh"].contains(url.pathExtension.lowercased()) else {throw WorkbenchError("请选择 .command 或 .sh 文件。")}
            let destination = try ExclusiveFile(url)
            let selection = settings
            let root = self.root
            let version = folder(item.id)
            let size = selection.launchSize(for:launcherWindow)
            let configured = selection.overrides[key(item.id)]?.memory ?? selection.memory
            perform("导出启动脚本") {report in
                let files = FileManager.default
                let scratch = files.temporaryDirectory.appendingPathComponent("PCLExport."+UUID().uuidString)
                try files.createDirectory(at:scratch,withIntermediateDirectories:false,attributes:[.posixPermissions:0o700])
                defer {try? files.removeItem(at:scratch)}
                var input = scope.input
                selection.attachJava(to:&input)
                input["java"] = selection.executable(item.id,in:root)
                input["scratch"] = scratch.path
                input["player"] = "Player"
                input["uuid"] = String(repeating:"0",count:32)
                input["demo"] = true
                input["xuid"] = "0"
                input["clientId"] = "0"
                input["width"] = Int(size.width.rounded())
                input["height"] = Int(size.height.rounded())
                if selection.launchSize == .fullscreen {input["advanced"] = ["confirmed":true,"fullscreen":true]}
                if configured > 0 {input["memory"] = min(Preferences.memoryLimit,max(1024,configured))}
                else {
                    let estimate:MemoryBudget = try await Core.call(.memory,["available":Preferences.availableGiB,"max":Preferences.memoryLimit])
                    input["memory"] = estimate.memory
                }
                let plan:LaunchPlan = try await Core.call(.launch,input){title,fraction in report(title,fraction*0.7)}
                guard plan.scratch == scratch.path else {throw WorkbenchError("启动临时目录不匹配。")}
                report("校验启动文件并生成脚本",0.75)
                let manifest = version.appendingPathComponent(item.id+".json")
                let task = Task.detached(priority:.userInitiated){try LaunchScript.render(plan:plan,manifest:manifest)}
                let bytes = try await withTaskCancellationHandler {try await task.value} onCancel:{task.cancel()}
                try Task.checkCancellation()
                try destination.publish(bytes,executable:true)
                NSWorkspace.shared.activateFileViewerSelecting([url])
                return "已导出本机试玩启动脚本"
            }
        } catch {failure = Message(text:error.localizedDescription)}
    }
}
