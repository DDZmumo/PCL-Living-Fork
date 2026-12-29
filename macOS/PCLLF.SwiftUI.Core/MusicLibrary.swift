// SPDX-License-Identifier: MPL-2.0
import Foundation
import Darwin
import AVFoundation

struct MusicTrack:Identifiable,Codable,Equatable,Sendable {
    static let extensions = ["mp3","m4a","aac","wav","aif","aiff","flac","caf"]
    let path:String
    let device:Int32
    let inode:UInt64
    var id:String {"\(device)/\(inode)"}
    var url:URL {URL(fileURLWithPath:path)}
    var title:String {url.deletingPathExtension().lastPathComponent}

    init(selected url:URL)throws {
        guard url.isFileURL,url.host == nil || url.host == "" || url.host == "localhost",
              Self.extensions.contains(url.pathExtension.lowercased()),
              url.path.rangeOfCharacter(from:.controlCharacters) == nil else {
            throw WorkbenchError("请选择受支持的本地音频文件。")
        }
        let target = url.standardizedFileURL
        let info = try target.resourceValues(forKeys:[.isSymbolicLinkKey,.isRegularFileKey,.volumeIsLocalKey])
        var data = stat()
        guard info.isSymbolicLink != true,info.isRegularFile == true,info.volumeIsLocal == true,
              lstat(target.path,&data) == 0,data.st_mode & S_IFMT == S_IFREG,
              data.st_size > 0,data.st_size <= 1_073_741_824 else {
            throw WorkbenchError("音频文件不可用，请选用 1 GiB 以内的本地文件。")
        }
        path = target.path
        device = data.st_dev
        inode = data.st_ino
    }
    var available:Bool {
        guard path.hasPrefix("/"),!path.utf8.contains(0),let item = try? Self(selected:url) else {return false}
        return item == self
    }
    func open() async throws -> MusicFile {
        guard available else {throw WorkbenchError("音频已移动或替换，请重新选择。")}
        let asset = AVURLAsset(url:url,options:[AVURLAssetReferenceRestrictionsKey:AVAssetReferenceRestrictions.forbidAll.rawValue])
        guard try await !asset.load(.hasProtectedContent),try await !asset.loadTracks(withMediaType:.audio).isEmpty,
              try await asset.loadTracks(withMediaType:.video).isEmpty else {throw WorkbenchError("请选择不受保护的音频文件。")}
        try Task.checkCancellation()
        let file = try AVAudioFile(forReading:url,commonFormat:.pcmFormatFloat32,interleaved:false)
        guard file.length > 0,file.length <= AVAudioFramePosition(UInt32.max),
              (1...8).contains(file.processingFormat.channelCount),
              (8000...192000).contains(file.processingFormat.sampleRate),available else {
            throw WorkbenchError("音频长度、声道数或采样率不受支持。")
        }
        return MusicFile(file:file)
    }
}

// Ownership moves from preparation to the main actor before scheduling. The
// decoder is never read from another task while AVAudioEngine is using it.
struct MusicFile:@unchecked Sendable {
    let file:AVAudioFile
    var duration:Double {Double(file.length)/file.processingFormat.sampleRate}
}

struct MusicPreferences:Codable,Equatable,Sendable {
    enum Mode:String,Codable,CaseIterable,Sendable {
        case sequential,shuffle,repeatOne
        var title:String {
            switch self {case .sequential:return "顺序播放";case .shuffle:return "随机播放";case .repeatOne:return "单曲循环"}
        }
        var symbol:String {
            switch self {case .sequential:return "arrow.right.to.line";case .shuffle:return "shuffle";case .repeatOne:return "repeat.1"}
        }
        var next:Self {switch self {case .sequential:return .shuffle;case .shuffle:return .repeatOne;case .repeatOne:return .sequential}}
    }
    enum GamePolicy:String,Codable,CaseIterable,Sendable {
        case unchanged,playInGame,pauseInGame
        var title:String {
            switch self {
            case .unchanged:return "保持播放状态"
            case .playInGame:return "启动后播放，退出后暂停"
            case .pauseInGame:return "启动后暂停，退出后播放"
            }
        }
    }
    enum SpectrumStyle:String,Codable,CaseIterable,Sendable {
        case bars,line
        var title:String {self == .bars ? "柱状":"线式"}
    }
    var tracks:[MusicTrack] = []
    var volume = 0.5
    var mode = Mode.shuffle
    var automatic = false
    var game = GamePolicy.unchanged
    var visualize = true
    var style = SpectrumStyle.bars

    var normalized:Self {
        var copy = self
        copy.volume = volume.isFinite ? max(0,min(1,volume)):0.35
        var seen = Set<String>()
        copy.tracks = tracks.prefix(512).filter {item in
            item.path.hasPrefix("/") && !item.path.utf8.contains(0) && seen.insert(item.id).inserted
        }
        return copy
    }
}

struct MusicQueue {
    private(set) var tracks:[MusicTrack] = []
    private(set) var current:MusicTrack?
    private var history:[String] = []
    private var upcoming:[String] = []
    var index:Int? {tracks.firstIndex{$0.id == current?.id}}

    mutating func replace(_ items:[MusicTrack]) {
        let prior = index ?? 0
        let id = current?.id
        tracks = items
        let valid = Set(items.map(\.id))
        history.removeAll{!valid.contains($0)}
        upcoming = []
        current = items.first{$0.id == id} ?? (items.isEmpty ? nil:items[min(prior,items.count-1)])
    }
    mutating func select(_ item:MusicTrack) {
        guard tracks.contains(item) else {return}
        if let old = current,old != item {
            history.append(old.id)
            if history.count > 512 {history.removeFirst()}
        }
        upcoming.removeAll{$0 == item.id}
        current = item
    }
    mutating func step(mode:MusicPreferences.Mode,previous:Bool = false,automatic:Bool = false,
                       ignoring failed:Set<String> = []) -> MusicTrack? {
        guard let start = index,!tracks.isEmpty else {return nil}
        if automatic && mode == .repeatOne,let current,!failed.contains(current.id) {return current}
        if mode == .shuffle {
            if previous {
                while let id = history.popLast() {
                    if let item = tracks.first(where:{$0.id == id}),!failed.contains(id) {
                        if let current {upcoming.append(current.id)}
                        current = item
                        return item
                    }
                }
            }
            if upcoming.isEmpty {
                upcoming = tracks.map(\.id).filter{$0 != current?.id && !failed.contains($0)}.shuffled()
            }
            while let id = upcoming.popLast() {
                if let item = tracks.first(where:{$0.id == id}),!failed.contains(id) {
                    select(item)
                    return item
                }
            }
        }
        for step in 1...tracks.count {
            let index = (start + (previous ? -step:step) + tracks.count) % tracks.count
            let item = tracks[index]
            guard !failed.contains(item.id) else {continue}
            select(item)
            return item
        }
        return nil
    }
}
