// SPDX-License-Identifier: MPL-2.0
import Foundation

struct TransferMetrics:Decodable,Equatable,Sendable {
    var downloadRate:Int64?
    var readRate:Int64?
    var writeRate:Int64?
    var remainingFiles:Int?
    var activeDownloads:Int?
    var downloadLimit:Int?
    var estimated = false
}

// A task may call multiple core operations in sequence. This scope follows
// those calls only, without sharing a global observer with scans or searches.
enum TaskSignals {
    @TaskLocal static var transfers:TransferPreferences?
    @TaskLocal static var sample:(@Sendable (TransferMetrics)->Void)?
}

struct WorkItem:Identifiable {
    enum Kind {case operation, transfer, launch}
    struct Stage:Identifiable {
        enum State {case waiting, running, completed, failed, skipped}
        let id = UUID()
        let name:String
        var detail:String = ""
        var state:State = .waiting
    }
    let id = UUID()
    let title:String
    let kind:Kind
    var key:String?
    var scope:String?
    var writesGroup = false
    var queued = false
    var canCancel:Bool
    var fraction:Double = 0
    var stopping = false
    var error:String?
    var stages:[Stage]
    var metrics = TransferMetrics()
    var sampledAt:TimeInterval?
    var currentStage:String {stages.first{$0.state == .running}?.name ?? title}
    var failed:Bool {error != nil}

    init(title:String,canCancel:Bool,kind:Kind = .operation,steps:[String] = []) {
        self.title = title
        self.canCancel = canCancel
        self.kind = kind
        stages = steps.map {Stage(name:$0)}
        if !stages.isEmpty {stages[0].state = .running}
    }

    mutating func advance(_ caption:String,_ progress:Double,detail:String = "") {
        guard !stopping, !failed, progress.isFinite else {return}
        // Counts such as （24/817） describe the current operation, not a new stage.
        var name = caption
        var description = detail
        if let suffix = caption.range(of:#"（[0-9]+/[0-9]+）$"#,options:.regularExpression) {
            name = String(caption[..<suffix.lowerBound])
            description = String(caption[suffix].dropFirst().dropLast())
        }
        if name.isEmpty {return}
        fraction = max(fraction,min(1,progress))
        if let active = stages.firstIndex(where:{$0.state == .running}) {
            if stages[active].name == name {
                if description != stages[active].detail {stages[active].detail = description}
                return
            }
            stages[active].state = .completed
        }
        if let index = stages.firstIndex(where:{$0.name == name && $0.state == .waiting}) {
            for idx in stages.indices where idx < index && stages[idx].state == .waiting {stages[idx].state = .skipped}
            stages[index].state = .running
            stages[index].detail = description
        } else {
            let stage = Stage(name:name,detail:description,state:.running)
            if let next = stages.firstIndex(where:{$0.state == .waiting}) {
                stages.insert(stage,at:next)
            } else {stages.append(stage)}
        }
        if stages.count > 80 {stages.removeFirst(stages.count-80)}
    }

    mutating func apply(_ update:TransferMetrics) {
        metrics = update
        sampledAt = ProcessInfo.processInfo.systemUptime
    }
    func currentMetrics(at now:TimeInterval)->TransferMetrics {
        guard let sampledAt, now-sampledAt > 1.5 else {return metrics}
        // A transfer may have stopped while another stage runs. Never leave
        // the last nonzero rate painted on screen indefinitely.
        return TransferMetrics(downloadRate:metrics.downloadRate.map {_ in 0},
            readRate:metrics.readRate.map {_ in 0},writeRate:metrics.writeRate.map {_ in 0},
            remainingFiles:metrics.remainingFiles,activeDownloads:nil,downloadLimit:nil,estimated:metrics.estimated)
    }
    mutating func fail(_ text:String) {
        error = text
        canCancel = false
        for i in stages.indices {
            if stages[i].state == .running {stages[i].state = .failed}
            if stages[i].state == .waiting {stages[i].state = .skipped}
        }
    }
}

extension ProfileStorage {
    private var journal:URL {directory.appendingPathComponent("last-run-v1.json")}
    func saveRun(_ run:GameRunRecord) throws {
        try JSONEncoder().encode(run).write(to:journal,options:.atomic)
    }
    func previousRun()->GameRunRecord? {
        guard let info = try? journal.resourceValues(forKeys:[.fileSizeKey,.isRegularFileKey,.isSymbolicLinkKey]),
              info.isRegularFile == true,info.isSymbolicLink == false,(info.fileSize ?? 0) < 65536,
              let data = try? Data(contentsOf:journal),
              var run = try? JSONDecoder().decode(GameRunRecord.self,from:data),
              run.folder.isFileURL,run.folder.lastPathComponent == run.id,
              run.folder.deletingLastPathComponent().lastPathComponent == "versions" else {return nil}
        // A previous launcher did not observe the game's exit. Preserve the
        // missing exit code; an old PID is never attached to this session.
        if run.ended == nil {run.interrupted = true}
        return run
    }
}

extension TransferMetrics {
    static func aggregate(_ samples:[TransferMetrics])->TransferMetrics {
        func sum<T:AdditiveArithmetic>(_ path:KeyPath<TransferMetrics,T?>)->T? {
            let values = samples.compactMap{$0[keyPath:path]}
            return values.isEmpty ? nil:values.reduce(.zero,+)
        }
        let files = sum(\.remainingFiles)
        return .init(downloadRate:sum(\.downloadRate),readRate:sum(\.readRate),writeRate:sum(\.writeRate),
                     remainingFiles:files,activeDownloads:sum(\.activeDownloads),downloadLimit:sum(\.downloadLimit),
                     estimated:samples.contains{$0.estimated || (files != nil && $0.remainingFiles == nil)})
    }
}
