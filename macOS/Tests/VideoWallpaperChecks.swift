// SPDX-License-Identifier: MPL-2.0
import AppKit
import AVFoundation

@MainActor enum VideoWallpaperChecks {
    private static func require(_ condition:Bool,_ message:String) throws {
        if !condition {throw WorkbenchError("视频壁纸检查失败 · "+message)}
    }
    static func run(_ directory:URL) async throws {
        let url = directory.appendingPathComponent(UUID().uuidString+".mov")
        defer {try? FileManager.default.removeItem(at:url)}
        try await makeSilentMovie(url)
        let still = try await VideoWallpaper(url:url,motion:false)
        try require(still.player == nil && still.poster.size.width > 0 && still.usable,"静止首帧")
        var settings = Preferences()
        settings.videoWallpaper = url.path
        let style = WorkbenchStyle(dark:true,glass:true,motion:false,strength:0.85)
        let frame = CGSize(width:720,height:280)
        let log = WallpaperScene.selected(settings,image:nil,video:still,size:frame,style:style)
        try require(log?.identity == url.path && log?.picture === still.poster && log?.player == nil,
                    "仅选择视频时日志页使用首帧，不启用额外播放队列")
        settings.videoWallpaper = nil
        try require(WallpaperScene.selected(settings,image:nil,video:still,size:frame,style:style) == nil,
                    "清空后忽略尚未释放的首帧，恢复窗后磨砂")
        let movie = try await VideoWallpaper(url:url,motion:true)
        guard let player = movie.player,let asset = player.currentItem?.asset else {
            throw WorkbenchError("视频循环播放器没有载入测试文件。")
        }
        let tracks = try await asset.load(.tracks)
        try require(player.isMuted && tracks.count == 1 && tracks[0].mediaType == .video,"只加载视频轨")
        player.play()
        for _ in 0..<100 where movie.completedLoops == 0 {
            try await Task.sleep(for:.milliseconds(50))
        }
        try require(movie.completedLoops > 0 && movie.usable,"循环播放")
        player.pause()
        try require(player.rate == 0,"暂停")
        player.play()
        try require(player.rate > 0,"恢复")
        player.pause()
        try FileManager.default.removeItem(at:url)
        try require(!movie.usable && !still.usable,"源文件被移走时降级")
        do {
            _ = try await VideoWallpaper(url:url,motion:true)
            throw WorkbenchError("移走的文件仍能载入。")
        } catch is CocoaError {}
        print("PASS local video wallpaper, video-only playback, looping, pause, resume, reduced motion and missing file")
    }

    static func makeSilentMovie(_ url:URL) async throws {
        let writer = try AVAssetWriter(outputURL:url,fileType:.mov)
        let input = AVAssetWriterInput(mediaType:.video,outputSettings:[
            AVVideoCodecKey:AVVideoCodecType.h264,AVVideoWidthKey:96,AVVideoHeightKey:64])
        let pixels = AVAssetWriterInputPixelBufferAdaptor(assetWriterInput:input,sourcePixelBufferAttributes:[
            kCVPixelBufferPixelFormatTypeKey as String:kCVPixelFormatType_32BGRA,
            kCVPixelBufferWidthKey as String:96,kCVPixelBufferHeightKey as String:64])
        try require(writer.canAdd(input),"本地视频编码器")
        writer.add(input)
        try require(writer.startWriting(),"写入测试视频")
        defer {if writer.status == .writing {writer.cancelWriting()}}
        writer.startSession(atSourceTime:.zero)
        guard let pool = pixels.pixelBufferPool else {throw WorkbenchError("测试视频缓存不可用。")}
        for i in 0..<12 {
            for _ in 0..<200 where !input.isReadyForMoreMediaData {try await Task.sleep(for:.milliseconds(5))}
            var buffer:CVPixelBuffer?
            guard input.isReadyForMoreMediaData,
                  CVPixelBufferPoolCreatePixelBuffer(nil,pool,&buffer) == kCVReturnSuccess,let buffer,
                  CVPixelBufferLockBaseAddress(buffer,[]) == kCVReturnSuccess else {throw WorkbenchError("测试视频帧不可用。")}
            memset(CVPixelBufferGetBaseAddress(buffer),Int32(i*20),CVPixelBufferGetDataSize(buffer))
            CVPixelBufferUnlockBaseAddress(buffer,[])
            try require(pixels.append(buffer,withPresentationTime:.init(value:Int64(i),timescale:24)),"编码测试帧")
        }
        input.markAsFinished()
        await writer.finishWriting()
        try require(writer.status == .completed,"完成测试视频")
    }
}
