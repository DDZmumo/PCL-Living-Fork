// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import AVFoundation

// Exercise the real NSHostingView. The encoder receives pixels from this view
// alone, never from a display, the window server, or the user's desktop.
@MainActor enum MotionPreview {
    private static let fps:Int32 = 30

    static func record(_ window:NSWindow,view:NSView,store:WorkbenchStore,out:URL) async throws {
        guard store.preview,view.window === window,!window.isVisible else {
            throw WorkbenchError("动效录制只允许使用独立的测试窗口。")
        }
        let initialSettings = store.settings
        let initialNavigation = store.nav
        let initialMode = store.accountMode
        defer {
            store.nav = initialNavigation
            store.settings = initialSettings
            store.accountMode = initialMode
        }
        // Use only in-memory preview identities. Switching the selected ID moves
        // the actual account deck, including its depth and overlap animations.
        let traveler = LocalPlayer(id:"aabbccddeeff40118090987654321012",name:"Traveler")
        store.settings.offlineProfiles = [traveler,LocalPlayer(id:"ffeeddccbbaa482286290123456789ab",name:"Sky")]
        window.layoutIfNeeded()
        let width = Int(view.bounds.width), height = Int(view.bounds.height)
        guard width > 0,height > 0,width%2 == 0,height%2 == 0,
              let image = view.bitmapImageRepForCachingDisplay(in:view.bounds) else {
            throw WorkbenchError("无法取得动效预览位图。")
        }
        let url = out.appendingPathComponent("Motion.mp4")
        let staging = out.appendingPathComponent("Motion-\(UUID().uuidString).mp4")
        defer {try? FileManager.default.removeItem(at:staging)}
        let writer = try AVAssetWriter(outputURL:staging,fileType:.mp4)
        let video = AVAssetWriterInput(mediaType:.video,outputSettings:[
            AVVideoCodecKey:AVVideoCodecType.h264,AVVideoWidthKey:width,AVVideoHeightKey:height,
            AVVideoCompressionPropertiesKey:[AVVideoAverageBitRateKey:7_000_000,
                                             AVVideoExpectedSourceFrameRateKey:Int(fps),
                                             AVVideoMaxKeyFrameIntervalKey:Int(fps)*2]])
        let source = AVAssetWriterInputPixelBufferAdaptor(assetWriterInput:video,sourcePixelBufferAttributes:[
            kCVPixelBufferPixelFormatTypeKey as String:kCVPixelFormatType_32BGRA,
            kCVPixelBufferWidthKey as String:width,kCVPixelBufferHeightKey as String:height,
            kCVPixelBufferCGImageCompatibilityKey as String:true,
            kCVPixelBufferCGBitmapContextCompatibilityKey as String:true])
        guard writer.canAdd(video) else {throw WorkbenchError("无法添加 H.264 视频轨。")}
        writer.add(video)
        guard writer.startWriting() else {throw writer.error ?? WorkbenchError("无法创建预览视频。")}
        defer {if writer.status == .writing {writer.cancelWriting()}}
        writer.startSession(atSourceTime:.zero)
        guard let pool = source.pixelBufferPool else {throw WorkbenchError("无法分配预览缓存。")}

        let origin = window.frame.origin
        let left = NSScreen.screens.map(\.frame.minX).min() ?? 0
        window.setFrameOrigin(NSPoint(x:left-window.frame.width-128,y:origin.y))
        window.orderBack(nil)
        defer {window.orderOut(nil);window.setFrameOrigin(origin)}
        let process = ProcessInfo.processInfo
        let activity = process.beginActivity(options:.userInitiatedAllowingIdleSystemSleep,reason:"工作台动效预览")
        defer {process.endActivity(activity)}
        try await Task.sleep(for:.milliseconds(420))

        var number:Int64 = 0
        var frames = Set<UInt64>()
        var movingShots = 0
        let clock = ContinuousClock()
        func shot(_ count:Int, action:()->Void) async throws {
            let start = clock.now
            let before = frames.count
            action()
            for index in 0..<count {
                try await clock.sleep(until:start.advanced(by:.nanoseconds(Int64(index)*1_000_000_000/Int64(fps))))
                while !video.isReadyForMoreMediaData {
                    guard writer.status == .writing, start.duration(to:clock.now) < .seconds(20) else {
                        throw writer.error ?? WorkbenchError("视频编码超时。")
                    }
                    try await Task.sleep(for:.milliseconds(4))
                }
                try autoreleasepool {
                    let (pixel,signature) = try capture(view,image:image,pool:pool,width:width,height:height)
                    guard source.append(pixel,withPresentationTime:CMTime(value:number,timescale:fps)) else {
                        throw writer.error ?? WorkbenchError("无法写入视频帧。")
                    }
                    frames.insert(signature)
                    number += 1
                }
                await Task.yield()
            }
            if frames.count-before >= 4 {movingShots += 1}
        }

        let installed = Set(store.scan.instances.map(\.id))
        let game = store.downloadHistory.catalog.first(where:{$0.type == "release" && !installed.contains($0.id)}) ??
            GameRelease(id:"1.21.3",type:"release",date:"2024-10-23")
        try await shot(27) {}
        try await shot(30) {store.settings.expanded = true}
        try await shot(28) {store.settings.expanded = false}
        try await shot(40) {store.nav.push(.library)}
        if let item = store.current {
            try await shot(37) {store.nav.push(.instance(item.id,.overview))}
            try await shot(26) {store.goBack()}
        }
        try await shot(38) {store.nav.visit(.download(.game))}
        try await shot(39) {store.nav.push(.install(game))}
        try await shot(26) {store.goBack()}
        try await shot(37) {store.nav.visit(.settings(.appearance))}
        try await shot(35) {store.settings.theme = .light}
        try await shot(34) {store.nav.visit(.home)}
        try await shot(48) {store.openAccounts(.offline)}
        try await shot(36) {store.settings.playerID = traveler.id}
        try await shot(40) {store.openAccounts(.microsoft)}
        try await shot(34) {store.settings.theme = .dark}
        try await shot(38) {
            store.goBack()
            store.settings.playerID = initialSettings.playerID
        }

        guard frames.count >= 20,movingShots >= 3 else {
            throw WorkbenchError("动效录制缺少过渡帧（\(frames.count) 个画面）。请检查系统的减少动态效果设置。")
        }
        writer.endSession(atSourceTime:CMTime(value:number,timescale:fps))
        video.markAsFinished()
        await writer.finishWriting()
        guard writer.status == .completed else {throw writer.error ?? WorkbenchError("视频编码未完成。")}
        let asset = AVURLAsset(url:staging)
        let tracks = try await asset.loadTracks(withMediaType:.video)
        let audio = try await asset.loadTracks(withMediaType:.audio)
        let duration = try await asset.load(.duration)
        guard tracks.count == 1,audio.isEmpty,abs(duration.seconds-Double(number)/Double(fps)) < 0.1 else {
            throw WorkbenchError("预览视频验证失败。")
        }
        if FileManager.default.fileExists(atPath:url.path) {
            _ = try FileManager.default.replaceItemAt(url,withItemAt:staging)
        } else {try FileManager.default.moveItem(at:staging,to:url)}
        print("PASS motion preview",number,"frames,",frames.count,"distinct,",movingShots,"moving shots,",fps,"fps")
    }

    private static func capture(_ view:NSView,image:NSBitmapImageRep,pool:CVPixelBufferPool,
                                width:Int,height:Int) throws -> (CVPixelBuffer,UInt64) {
        view.layoutSubtreeIfNeeded()
        // cacheDisplay draws only the content. Clear the transparent gutters
        // when the rail changes width so a previous frame cannot show through.
        if let bytes = image.bitmapData {memset(bytes,0,image.bytesPerRow*image.pixelsHigh)}
        view.cacheDisplay(in:view.bounds,to:image)
        var target:CVPixelBuffer?
        guard CVPixelBufferPoolCreatePixelBuffer(nil,pool,&target) == kCVReturnSuccess,let target,
              CVPixelBufferLockBaseAddress(target,[]) == kCVReturnSuccess else {
            throw WorkbenchError("无法取得视频像素区。")
        }
        defer {CVPixelBufferUnlockBaseAddress(target,[])}
        let row = CVPixelBufferGetBytesPerRow(target)
        guard let address = CVPixelBufferGetBaseAddress(target),let snapshot = image.cgImage,
              let context = CGContext(data:address,width:width,height:height,bitsPerComponent:8,
                bytesPerRow:row,space:CGColorSpaceCreateDeviceRGB(),
                bitmapInfo:CGBitmapInfo.byteOrder32Little.rawValue | CGImageAlphaInfo.premultipliedFirst.rawValue)
        else {throw WorkbenchError("无法创建帧绘图环境。")}
        let bounds = CGRect(x:0,y:0,width:width,height:height)
        context.setFillColor(CGColor(gray:0.065,alpha:1))
        context.fill(bounds)
        context.draw(snapshot,in:bounds)
        // A sparse, deterministic fingerprint verifies that the view animated.
        var signature:UInt64 = 0
        for y in stride(from:3,to:height,by:17) {
            for x in stride(from:5,to:width,by:19) {
                let pixel = address.load(fromByteOffset:y*row+x*4,as:UInt32.self)
                signature = (signature &* 31) &+ UInt64(pixel)
            }
        }
        return (target,signature)
    }
}
