// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

@MainActor enum ArchiveQueueChecks {
    static func run() async throws {
        _ = NSApplication.shared
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        let store = WorkbenchStore(storage:ProfileStorage(directory:folder),service:AccountService(clientID:""),preview:true)
        let history = store.downloadHistory
        let window = WorkbenchWindow(frame:NSRect(x:0,y:0,width:720,height:360))
        defer {window.contentView = nil}
        func project(_ id:String)->Project {
            Project(id:id,title:id,author:"",summary:"",kind:"modpack",downloads:0)
        }
        let first = project("One"), second = project("Two"), curse = project("cf:10")
        let a = try PackLease(title:first.title), b = try PackLease(title:second.title)
        let c = try CurseLease(title:curse.title)
        history.pendingPacks[second.id] = b
        history.pendingCurse[curse.id] = c
        var received:[PackLease] = []
        func mount(_ project:Project) {
            window.contentView = NSHostingView(rootView:ModpackOnline(selected:project){received.append($0)}.environmentObject(store))
            window.layoutIfNeeded()
        }
        func verify(_ count:Int,_ item:PackLease) async throws {
            for _ in 0..<100 where received.count < count {
                window.contentView?.layoutSubtreeIfNeeded()
                try await Task.sleep(for:.milliseconds(10))
            }
            guard received.count == count,received.last === item else {throw WorkbenchError("整合包预览与项目不匹配。")}
        }
        var running = WorkItem(title:first.id,canCancel:true,kind:.transfer)
        running.key = first.archiveKey
        store.previewJobs([running])
        mount(first)
        try await Task.sleep(for:.milliseconds(40))
        guard received.isEmpty else {throw WorkbenchError("另一项目的整合包被提前取出。")}
        history.pendingPacks[first.id] = a
        store.previewJobs([])
        try await verify(1,a)
        mount(second)
        try await verify(2,b)
        mount(first)
        try await verify(3,a)
        guard history.pendingPacks[second.id] === b,history.pendingCurse[curse.id] === c,
              Set([first.archiveKey,second.archiveKey,curse.archiveKey]).count == 3 else {
            throw WorkbenchError("并行下载覆盖了其他项目待确认的整合包。")
        }
        print("PASS concurrent archive previews, project reentry and independent CurseForge leases")
    }
}
