// SPDX-License-Identifier: MPL-2.0
import Foundation
import Darwin

@MainActor
enum GameProcessTests {
    private static func check(_ ok: Bool, _ message: String) throws {
        if !ok { throw WorkbenchError("游戏进程测试失败（\(message)）") }
    }

    static func run(_ directory: URL) async throws {
        let forwarded="Proxy=http://127.0.0.1:37000/https/sessionserver.example.test/path, authlibinjector.yggdrasil.prefetched=abcdef"
        let mask=GameLogMask(secrets:[],authentication:true)
        try check(mask.apply(forwarded)=="Proxy=[已隐藏], [已隐藏]" &&
                  GameLogMask(secrets:[],authentication:false).apply(forwarded)==forwarded,"验证服务二次转发和预取元数据脱敏")
        let files = FileManager.default
        let root = directory.appendingPathComponent("游戏进程 \(UUID().uuidString)", isDirectory: true)
        try files.createDirectory(at: root, withIntermediateDirectories: true)
        defer { try? files.removeItem(at: root) }
        let bin = root.appendingPathComponent("测试 JDK.jdk/Contents/Home/bin", isDirectory: true)
        let game = root.appendingPathComponent("实例 #1", isDirectory: true)
        let scratch = root.appendingPathComponent("临时目录", isDirectory: true)
        for folder in [bin, game, scratch] { try files.createDirectory(at: folder, withIntermediateDirectories: true) }

        let controller = GameProcess()
        defer { controller.stop() }
        let session = AccountSession(
            account: GameAccount(id: String(repeating: "a", count: 32), name: "Test", isDemo: false),
            accessToken: "fixture-" + UUID().uuidString, xuid: "0", clientID: "0", multiplayer: false, chat: false)
        let marker = "${auth_access_token}"
        let classpath = "/Volumes/游戏 盘/依赖 #1.jar:/Volumes/游戏 盘/原版.jar"
        let arguments = ["-cp", classpath, "a b", "\"quote\"", "中文\\path", "", "--accessToken", marker]

        func plan(_ name: String, _ values: [String], script: String? = nil) throws -> LaunchPlan {
            let path = bin.appendingPathComponent(name)
            if let script {
                try ("#!/bin/sh\n" + script).write(to: path, atomically: true, encoding: .utf8)
                try files.setAttributes([.posixPermissions: 0o700], ofItemAtPath: path.path)
            }
            return LaunchPlan(java: path.path, workingDirectory: game.path, scratch: scratch.path, arguments: values)
        }

        func runChild(_ input: LaunchPlan, cancel: Bool = false,
                      observe:@escaping @MainActor (LaunchObservation)->Void = {_ in}) async throws -> (Int32, String) {
            var exits: [Int32] = []
            var batches: [String] = []
            try controller.start(plan: input, session: session, onLine: { text in
                batches.append(text)
                if cancel && text.contains("READY") { controller.stop() }
            }, onExit: { exits.append($0) },onObservation:observe)
            if cancel {
                var blocked = false
                do {
                    try controller.start(plan: input, session: session, onLine: { _ in }, onExit: { _ in })
                } catch is WorkbenchError { blocked = true }
                try check(blocked, "重复启动")
            }
            let deadline = ContinuousClock.now + .seconds(8)
            while exits.isEmpty {
                try check(ContinuousClock.now < deadline, "等待子进程超时")
                try await Task.sleep(nanoseconds: 10_000_000)
            }
            try check(exits.count == 1, "退出通知次数")
            let log = batches.joined(separator: "\n")
            try check(!log.contains(session.accessToken), "日志中的模拟凭据")
            try check(batches.allSatisfy { $0.utf8.count < 9000 }, "日志分批上限")
            return (exits[0], log)
        }

        // Invalid input must be rejected before attempting to run the missing executable.
        for invalid in [[marker], ["--accessToken", "wrong"], arguments + [marker],
                        arguments + ["--accessToken", marker], arguments + ["\0"]] {
            var rejected = false
            do {
                try controller.start(plan: plan("missing", invalid), session: session,
                                     onLine: { _ in }, onExit: { _ in })
            } catch is WorkbenchError { rejected = true }
            try check(rejected, "无效的启动参数")
        }
        var failed = false
        do {
            try controller.start(plan: plan("missing", arguments), session: session,
                                 onLine: { _ in }, onExit: { _ in })
        } catch { failed = true }
        try check(failed, "不存在的 Java")

        // The script contains no credential. It reads the simulated value from the pipe
        // and writes it across two reads to exercise the joint stdout/stderr redactor.
        let sample = try plan("java", arguments, script: #"""
            [ "$#" = 1 ] && [ "$1" = "@/dev/stdin" ] || exit 41
            [ -z "$JAVA_TOOL_OPTIONS$_JAVA_OPTIONS$JDK_JAVA_OPTIONS" ] || exit 42
            [ -n "$LANG" ] && [ "$LC_CTYPE" = "en_US.UTF-8" ] || exit 51
            [ "$JAVA_HOME/bin/java" -ef "$0" ] && [ "$JAVA_HOME/bin" = "${PATH%%:*}" ] || exit 52
            [ "$PWD" -ef "$JAVA_HOME/../../../实例 #1" ] && [ "$TMPDIR" -ef "../临时目录" ] || exit 53
            IFS= read -r value && [ "$value" = '"-cp"' ] || exit 54
            IFS= read -r value && [ "$value" = '"/Volumes/游戏 盘/依赖 #1.jar:/Volumes/游戏 盘/原版.jar"' ] || exit 55
            IFS= read -r value && [ "$value" = '"a b"' ] || exit 43
            IFS= read -r value && [ "$value" = '"\"quote\""' ] || exit 44
            IFS= read -r value && [ "$value" = '"中文\\path"' ] || exit 45
            IFS= read -r value && [ "$value" = '""' ] || exit 46
            IFS= read -r value && [ "$value" = '"--accessToken"' ] || exit 47
            IFS= read -r value || exit 48
            if IFS= read -r extra; then exit 49; fi
            value=${value#\"}
            value=${value%\"}
            printf '%020000d%s\n' 0 "$value"
            i=0
            while [ "$i" -lt 200 ]; do printf 'line %s\n' "$i"; i=$((i+1)); done
            prefix=${value%????}
            printf '%s' "$prefix"
            /bin/sleep 0.15
            printf '%s\n' "${value#"$prefix"}" >&2
            printf 'tail'
            """#)
        let (code, log) = try await runChild(sample)
        try check(code == 0, "参数管道或转义，退出码 \(code)")
        try check(log.contains("[已隐藏]") && !log.contains("fixture-"), "分块脱敏")
        try check(log.hasSuffix("tail"), "最后一行未换行")

        var signals = LaunchObservation()
        let xml = try plan("xml",arguments,script:#"""
            while IFS= read -r entry; do value=$entry; done
            value=${value#\"}
            value=${value%\"}
            first=${value%????}
            printf 'normal before\n'
            printf '  <log4j:Event logger="net.minecraft.client.Game" timestamp="1798541278592" level="INFO" thread="Render thread">\r\n'
            printf '    <log4j:Message><![CDATA[Created: minecraft:textures/atlas/blocks.png-atlas\r\n第二行]]></log4j:Message>\r\n'
            printf '  </log4j:Event>\r\n'
            printf '<log4j:Event timestamp="1798541278592" level="ERROR" logger="a&amp;b" thread="worker">\n'
            printf '<log4j:Message><![CDATA[%s]]><![CDATA[%s]]></log4j:Message>\n' "$first" "${value#"$first"}"
            printf '<log4j:Throwable><![CDATA[example.TestException: 401\n\tat Foo.bar(Foo.java:42)\n]]></log4j:Throwable>\n'
            printf '</log4j:Event>\nnormal after\n'
            printf '  <log4j:Event logger="unfinished"'
            """#)
        let (xmlCode,formatted) = try await runChild(xml, observe:{signals = $0})
        try check(xmlCode == 0 && signals.ready && !signals.crashed,"XML 启动信号")
        try check(formatted.hasPrefix("normal before\n[") && formatted.contains("] [Render thread/INFO] [net.minecraft.client.Game]: Created: minecraft:textures/atlas/blocks.png-atlas\n第二行"),"多行 XML 游戏消息")
        try check(formatted.contains("[worker/ERROR] [a&b]: [已隐藏]\nexample.TestException: 401\n\tat Foo.bar(Foo.java:42)"),"异常栈、实体及 CDATA 脱敏")
        try check(!formatted.contains("fixture-") && !formatted.contains("<![CDATA[") &&
                  formatted.hasSuffix("normal after\n  <log4j:Event logger=\"unfinished\""),"混合日志与截断事件")
        var lines = Log4jEvents()
        _ = lines.accept("<log4j:Event logger=\"unfinished\">")
        for _ in 0..<8 {_ = lines.accept(String(repeating:"x",count:16384))}
        try check(lines.accept("normal") == ["normal"],"无结束标志的 XML 限制缓冲")
        let large = arguments + [String(repeating: "x", count: 200_000)]
        let fast = try await runChild(plan("quick", large, script: "exit 37\n"))
        try check(fast.0 == 37, "参数写入时快速退出")
        let cancelled = try await runChild(plan("cancel", arguments, script: "echo READY\nexec /bin/sleep 5\n"), cancel: true)
        try check(cancelled.0 == SIGTERM, "停止游戏")
        let restarted = try await runChild(plan("restart", arguments, script: "exit 0\n"))
        try check(restarted.0 == 0, "取消后重启")
    }
}
