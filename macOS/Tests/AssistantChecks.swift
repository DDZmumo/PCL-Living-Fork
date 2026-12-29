// SPDX-License-Identifier: MPL-2.0
import Foundation
import Darwin

@MainActor enum AssistantChecks {
    static func run(_ folder:URL) async throws {
        let check=WorkbenchTests.require
        let fixture=Process()
        let output=Pipe()
        fixture.executableURL=URL(fileURLWithPath:"/usr/bin/python3")
        fixture.arguments=["-I",URL(fileURLWithPath:#filePath).deletingLastPathComponent().appendingPathComponent("AgentFixture.py").path]
        fixture.standardOutput=output
        fixture.standardError=FileHandle.nullDevice
        try fixture.run()
        defer {if fixture.isRunning {fixture.terminate()}}
        let line=output.fileHandleForReading.availableData
        guard let port=Int(String(decoding:line,as:UTF8.self).trimmingCharacters(in:.whitespacesAndNewlines)) else {
            throw WorkbenchError("无法启动回环模型夹具。")
        }
        let base=folder.appendingPathComponent("Agent-"+UUID().uuidString)
        let storage=ProfileStorage(directory:base)
        defer {try? FileManager.default.removeItem(at:base)}
        var options=AssistantOptions()
        options.enabled=true
        options.endpoint="http://127.0.0.1:\(port)/v1"
        options.model="fixture"
        options.suggestions=true
        try AssistantKey.store("agent-only-fixture",for:options)
        let credential=try AssistantKey.read(options)
        try check(credential=="agent-only-fixture","按模型地址保存测试用密钥")
        var other=options
        other.endpoint="https://example.invalid/v1"
        try check(try AssistantKey.read(other).isEmpty,"新地址不能继承原服务的密钥")
        other.endpoint="http://example.invalid"
        try check(!other.valid,"拒绝向远程明文地址发送凭据")
        struct Discovery:Decodable {let models:[String]}
        let models:Discovery=try await Core.call(.agent,options.request("models",key:credential))
        try check(models.models==["fixture"],"通过主线代理客户端读取模型列表")
        let assistant=DesktopAssistant(storage:storage)
        func send(_ text:String) async throws {
            assistant.pendingText=text
            assistant.send(options)
            for _ in 0..<400 where assistant.running {try await Task.sleep(for:.milliseconds(50))}
            try check(!assistant.running && assistant.problem==nil,assistant.problem ?? "模型响应超时")
        }
        try await send("请在启动时打开日志。")
        guard let message=assistant.current.messages.last else {throw WorkbenchError("未收到回复")}
        try check(message.text=="本地响应" && message.changes.map(\.key)==["LaunchShowLog"],"流式响应、设置建议及命令和越界拦截")
        let prefs=Preferences()
        let review=try AssistantReview(current:prefs,changes:message.changes)
        try check(prefs.openLog != true && assistant.undo.isEmpty,"确认前不写设置")
        let applied=try assistant.apply(review,current:prefs)
        try check(applied.openLog==true && assistant.undo.count==1,"确认后应用")
        try check((try? review.reverse(current:prefs))==nil,"拒绝覆盖后续手动更改")
        let undo=try review.reverse(current:applied)
        try check(try assistant.apply(undo,current:applied).openLog==false && assistant.undo.isEmpty,"撤销设置")
        let loaded=DesktopAssistant(storage:storage)
        loaded.restoreHistory()
        try check(loaded.saved.first?.messages==assistant.current.messages,"本地恢复聊天历史")
        let bytes=try String(contentsOf:base.appendingPathComponent("AgentHistory.json"),encoding:.utf8)
        try check(!bytes.contains(credential),"历史中没有 API 密钥")
        other=options;other.model="different"
        assistant.pendingText="不要发送旧会话"
        assistant.send(other)
        try check(!assistant.running && assistant.problem != nil,"禁止切换模型后自动转发历史")
        assistant.diagnose("模拟崩溃摘要")
        try check(assistant.current.messages.isEmpty && assistant.draftDiagnosis,"崩溃摘要仅预填不自动发送")
        try await send(assistant.pendingText)
        try check(assistant.current.messages.last?.changes.isEmpty==true,"诊断中不调用设置工具")
        let thread=assistant.current.id
        assistant.remove(thread)
        try check(!assistant.saved.contains{$0.id==thread},"删除指定历史")
        try AssistantKey.store("",for:options)
        print("PASS 28 local OpenAI-compatible stream, key isolation, proposals, consent, stale undo, history and crash handoff")
    }
}
