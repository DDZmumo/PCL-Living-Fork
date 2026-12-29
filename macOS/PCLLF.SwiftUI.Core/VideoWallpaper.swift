// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit
import AVFoundation

/// A single local video track powers the whole scene. No audio tracks or
/// references to other files are carried into the playback composition.
@MainActor final class VideoWallpaper {
    let poster:NSImage
    let player:AVQueuePlayer?
    private let looper:AVPlayerLooper?
    #if WORKBENCH_CHECKS
    var completedLoops:Int {looper?.loopCount ?? 0}
    #endif
    private let url:URL
    private let fileID:AnyHashable
    var usable:Bool {
        guard looper?.status != .failed, player?.status != .failed,
              player?.currentItem?.status != .failed else {return false}
        return Self.identity(url) == fileID
    }
    private static func identity(_ url:URL)->AnyHashable? {
        guard url.isFileURL, ["mp4","mov","m4v"].contains(url.pathExtension.lowercased()),
              let values = try? URL(fileURLWithPath:url.path).resourceValues(forKeys:[.isRegularFileKey,.isSymbolicLinkKey,.fileResourceIdentifierKey]),
              values.isRegularFile == true, values.isSymbolicLink != true else {return nil}
        return values.fileResourceIdentifier as? AnyHashable
    }
    init(url:URL,motion:Bool) async throws {
        guard let fileID = Self.identity(url) else {throw CocoaError(.fileReadNoSuchFile)}
        self.url = url
        self.fileID = fileID
        let asset = AVURLAsset(url:url,options:[
            AVURLAssetReferenceRestrictionsKey:AVAssetReferenceRestrictions.forbidAll.rawValue
        ])
        let composition = AVMutableComposition()
        guard let source = try await asset.loadTracks(withMediaType:.video).first,
              let track = composition.addMutableTrack(withMediaType:.video,preferredTrackID:kCMPersistentTrackID_Invalid)
        else {throw CocoaError(.fileReadCorruptFile)}
        let range = try await source.load(.timeRange)
        guard range.duration.seconds.isFinite,range.duration.seconds > 0 else {throw CocoaError(.fileReadCorruptFile)}
        try track.insertTimeRange(range,of:source,at:.zero)
        track.preferredTransform = try await source.load(.preferredTransform)
        let generator = AVAssetImageGenerator(asset:composition)
        generator.maximumSize = CGSize(width:2560,height:2560)
        generator.appliesPreferredTrackTransform = true
        let cover = try await generator.image(at:.zero).image
        try Task.checkCancellation()
        poster = NSImage(cgImage:cover,size:.zero)
        if motion {
            let queue = AVQueuePlayer()
            queue.isMuted = true
            queue.allowsExternalPlayback = false
            looper = AVPlayerLooper(player:queue,templateItem:AVPlayerItem(asset:composition))
            player = queue
        } else {
            player = nil
            looper = nil
        }
    }
    deinit {player?.pause()}
}

/// Use the window's occlusion state instead of forcing the SwiftUI layout to
/// update on every video frame. The poster stays underneath until the first frame.
struct WallpaperVideoLayer:NSViewRepresentable {
    let player:AVQueuePlayer
    let paused:Bool
    final class Surface:NSView {
        private let video = AVPlayerLayer()
        private var paused = false
        override init(frame:NSRect) {
            super.init(frame:frame)
            video.videoGravity = .resize
            wantsLayer = true
            layer = video
        }
        required init?(coder:NSCoder) {nil}
        override func hitTest(_ point:NSPoint)->NSView? {nil}
        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            NotificationCenter.default.removeObserver(self,name:NSWindow.didChangeOcclusionStateNotification,object:nil)
            if let window {
                NotificationCenter.default.addObserver(self,selector:#selector(refresh),name:NSWindow.didChangeOcclusionStateNotification,object:window)
            }
            refresh()
        }
        func display(_ player:AVQueuePlayer?,paused:Bool) {
            if video.player !== player {
                video.player?.pause()
                video.player = player
            }
            self.paused = paused
            refresh()
        }
        @objc private func refresh() {
            guard let player = video.player else {return}
            if !paused && window?.occlusionState.contains(.visible) == true {
                if player.timeControlStatus == .paused {player.play()}
            } else {player.pause()}
        }
    }
    func makeNSView(context:Context)->Surface {Surface(frame:.zero)}
    func updateNSView(_ view:Surface,context:Context) {view.display(player,paused:paused)}
    static func dismantleNSView(_ view:Surface,coordinator:()) {view.display(nil,paused:true)}
}
