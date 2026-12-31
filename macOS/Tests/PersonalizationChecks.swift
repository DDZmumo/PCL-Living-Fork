// SPDX-License-Identifier: MPL-2.0
import AppKit
import AVFoundation
import SwiftUI

@MainActor enum PersonalizationChecks {
    private static func verify(_ value:Bool,_ reason:String)throws {
        guard value else {throw WorkbenchError("个性化检查失败 · "+reason)}
    }

    // Deliberately all zeros. The player under test uses the engine's offline
    // rendering mode, with no connection to an audio device or microphone.
    static func silence(_ url:URL)throws {
        let rate = 44_100.0
        guard let format = AVAudioFormat(standardFormatWithSampleRate:rate,channels:2),
              let buffer = AVAudioPCMBuffer(pcmFormat:format,frameCapacity:88_200),
              let data = buffer.floatChannelData else {throw WorkbenchError("无法分配静音测试缓冲区。")}
        for channel in 0..<2 {data[channel].initialize(repeating:0,count:88_200)}
        buffer.frameLength = 88_200
        let settings:[String:Any] = [AVFormatIDKey:kAudioFormatLinearPCM,AVSampleRateKey:rate,AVNumberOfChannelsKey:2,
            AVLinearPCMBitDepthKey:16,AVLinearPCMIsFloatKey:false,AVLinearPCMIsBigEndianKey:false]
        let file = try AVAudioFile(forWriting:url,settings:settings,commonFormat:.pcmFormatFloat32,interleaved:false)
        try file.write(from:buffer)
    }

    static func run(_ base:URL) async throws {
        let root = base.appendingPathComponent("静音测试-"+UUID().uuidString)
        let files = FileManager.default
        try files.createDirectory(at:root,withIntermediateDirectories:true)
        defer {try? files.removeItem(at:root)}
        var tracks:[MusicTrack] = []
        for i in 1...3 {
            let audio = root.appendingPathComponent("示例 \(i).wav")
            try silence(audio)
            tracks.append(try MusicTrack(selected:audio))
        }
        try verify(tracks.allSatisfy(\.available),"所选音轨可读")
        let link = root.appendingPathComponent("链接.wav")
        try files.createSymbolicLink(at:link,withDestinationURL:tracks[0].url)
        try verify((try? MusicTrack(selected:link)) == nil,"拒绝链接")
        try verify((try? MusicTrack(selected:URL(string:"https://example.invalid/audio.mp3")!)) == nil,"拒绝网络地址")
        var queue = MusicQueue()
        queue.replace(tracks)
        try verify(queue.step(mode:.sequential) == tracks[1] && queue.step(mode:.sequential,previous:true) == tracks[0],
                   "顺序及上一首")
        try verify(queue.step(mode:.sequential,previous:true) == tracks[2],"循环边界")
        let shuffled = queue.step(mode:.shuffle)
        try verify(shuffled != tracks[2] && queue.step(mode:.shuffle,previous:true) == tracks[2] &&
                   queue.step(mode:.shuffle) == shuffled,"随机历史与回退")
        var preferences = MusicPreferences(tracks:tracks+[tracks[0]],volume:2,mode:.sequential).normalized
        try verify(preferences.tracks.count == 3 && preferences.volume == 1,"去重与音量约束")
        let player = BackgroundMusicPlayer(offline:true)
        defer {player.configure(MusicPreferences())}
        func wait() async throws {
            for _ in 0..<300 where player.state == .loading {try await Task.sleep(for:.milliseconds(10))}
            try verify(player.state != .loading,"读取音轨超时")
        }
        player.configure(preferences)
        try await wait()
        try verify(player.state == .paused && player.duration == 2 && player.current == tracks[0],"准备时不自动输出")
        player.present(visible:true,motion:true)
        player.play()
        try verify(try player.renderSilence(1024),"离线静音渲染")
        try verify(player.playing && player.showingSpectrum,"播放与频谱同步")
        player.present(visible:false,motion:true)
        try verify(!player.showingSpectrum && player.playing,"窗口隐藏只暂停可视化")
        player.present(visible:true,motion:false)
        try verify(!player.showingSpectrum && player.playing,"性能模式只暂停可视化")
        player.present(visible:true,motion:true)
        player.pause()
        try verify(!player.playing && player.elapsed>0,"暂停位置")
        player.seek(0.5)
        try verify(player.progress == 0.5,"定位进度")
        player.play()
        try verify(try player.renderSilence(512),"定位后续播")
        player.next()
        try await wait()
        try verify(player.playing && player.current == tracks[1],"切换曲目")
        preferences.mode = .repeatOne
        player.configure(preferences)
        player.finishForTest()
        try await wait()
        try verify(player.playing && player.current == tracks[1],"单曲循环")
        preferences.game = .pauseInGame
        player.configure(preferences)
        player.gameChanged(running:true)
        try verify(player.state == .paused,"游戏启动时暂停")
        player.gameChanged(running:false)
        try verify(player.playing,"退出游戏后播放")
        preferences.game = .playInGame
        player.configure(preferences)
        player.gameChanged(running:true)
        player.gameChanged(running:false)
        try verify(!player.playing,"反向游戏策略")
        try spectrum()
        try await wallpaper(base:root,player:player)
        try files.removeItem(at:tracks[1].url)
        player.reload()
        try await wait()
        try verify(player.failed.contains(tracks[1].id),"已移动的音轨明确失败")
        player.next()
        try await wait()
        try verify(player.playing && player.current == tracks[2],"可跳过缺失文件")
        player.configure(MusicPreferences())
        try verify(player.state == .idle && files.fileExists(atPath:tracks[0].path),"移出列表不删除原文件")
        preferences.automatic = true
        let automatic = BackgroundMusicPlayer(offline:true)
        automatic.configure(preferences)
        for _ in 0..<300 where automatic.state == .loading {try await Task.sleep(for:.milliseconds(10))}
        try verify(automatic.playing,"自动播放偏好")
        automatic.configure(MusicPreferences())
        print("PASS 30 offline silent playback, queue, seeking, game policy, FFT, wallpaper palette, alignment and occlusion")
    }

    private static func spectrum()throws {
        // Mathematical sample arrays stay in the analyzer. No file or audio
        // output receives these samples.
        func peak(_ frequency:Double)throws -> Int {
            let input = MusicSamples()
            let analyzer = MusicSpectrum()
            input.setEnabled(true)
            let values = (0..<8192).map{Float(sin(2*Double.pi*frequency*Double($0)/44_100))}
            values.withUnsafeBufferPointer {input.append($0.baseAddress!,count:$0.count,sampleRate:44_100)}
            let frame = analyzer.frame(source:input,count:90,now:1)
            try verify(frame.allSatisfy{$0.isFinite && $0>=0 && $0<=1},"FFT 数值约束")
            guard let high = frame.max(),high>0.1,let index=frame.firstIndex(of:high) else {throw WorkbenchError("未检出测试频率。")}
            input.setEnabled(false)
            let quiet = analyzer.frame(source:input,count:90,now:2)
            try verify((quiet.max() ?? 1)<high,"关闭频谱后衰减")
            return index
        }
        let bass = try peak(85),middle = try peak(1000),top = try peak(8000)
        try verify(bass<middle && middle<top && (43...53).contains(middle),"双窗频谱的对数频段")
    }

    private static func wallpaper(base:URL,player:BackgroundMusicPlayer) async throws {
        let poster = NSImage(size:NSSize(width:192,height:64),flipped:false) {rect in
            NSColor.systemBlue.setFill();rect.fill()
            NSColor.systemRed.setFill();NSRect(x:0,y:0,width:36,height:64).fill()
            return true
        }
        let samples = WallpaperPalette.samples(poster)
        try verify(samples.count>=2 && samples[0].hue>170 && samples[0].hue<260,"主色与对比色分离")
        var preferences = Preferences()
        preferences.wallpaperEffects = WallpaperEffects(rail:.init(source:.wallpaper))
        try verify(WallpaperPalette.rail(settings:preferences,dark:true,picture:poster) != nil,"导航栏自动取色")
        preferences.wallpaperEffects?.strength = 0
        try verify(WallpaperPalette.rail(settings:preferences,dark:true,picture:poster) == nil,"零染色强度")
        let bounds = CGSize(width:480,height:300)
        let normal=WorkbenchStyle(dark:true,glass:true,motion:true,strength:0.85)
        let solid=WorkbenchStyle(dark:true,glass:false,motion:false,strength:0.85,wantsLiquidGlass:true)
        var native=normal
        native.wantsLiquidGlass=true
        try verify(!normal.liquidGlass && !solid.liquidGlass && solid.backdropDensity==1,
                   "关闭材质时保持不透明，原有磨砂可单独使用")
        try verify(native.liquidGlass == WorkbenchStyle.supportsLiquidGlass,"仅支持的系统开启液态玻璃")
        let still=WorkbenchStyle(dark:true,glass:true,motion:false,strength:0.85,wantsLiquidGlass:true)
        try verify(still.liquidGlass == native.liquidGlass,"减少动态效果不改变材质偏好")
        try verify(normal.windowDensity == 1 && solid.windowDensity == 1,
                   "原有磨砂和不透明模式保留原来的窗后材质")
        if native.liquidGlass {
            let lightest=WorkbenchStyle(dark:true,glass:true,motion:true,strength:0,wantsLiquidGlass:true)
            try verify(lightest.windowDensity < native.windowDensity && native.windowDensity < 0.60,
                       "透明玻璃下的 AppKit 窗后层随滑块变化且不遮住背景")
            try verify(lightest.backdropDensity < native.backdropDensity &&
                       native.backdropDensity < 0.40 && native.backdropDensity < normal.backdropDensity,
                       "液态玻璃的深色底保留窗后颜色并响应浓度调节")
            try verify(lightest.glassLight == 0 && native.glassLight > 0 && native.glassLight < 1,
                       "将面板不透明度调至零时清除补色，默认值保留窗后效果")
        }
        try verify(WallpaperPalette.rail(settings:Preferences(),dark:true,picture:nil)==nil,"未设置壁纸时没有取色来源")
        try verify(WallpaperScene.selected(Preferences(),image:poster,size:bounds,style:normal)==nil,"清除后不保留上次壁纸")
        var customized=Preferences()
        customized.wallpaper="/tmp/用户指定.png"
        try verify(WallpaperScene.selected(customized,image:poster,size:bounds,style:normal)?.opacity==0.748,"自选壁纸按现代版默认透明度显示")
        try verify(WallpaperScene.selected(customized,image:nil,size:bounds,style:normal)==nil,"丢失壁纸回退到窗后磨砂")
        let shared=WallpaperScene.spanning(customized,image:poster,video:nil,size:bounds,style:native)
        try verify((shared?.spansRail == true) == native.liquidGlass &&
                   WallpaperScene.spanning(customized,image:poster,video:nil,size:bounds,style:normal)==nil,
                   "仅透明玻璃模式共享静态壁纸坐标")
        for source in [WallpaperEffects.Tint.Source.theme,.custom] {
            var separate=customized
            separate.wallpaperEffects=WallpaperEffects(rail:.init(source:source))
            try verify(WallpaperScene.spanning(separate,image:poster,video:nil,size:bounds,style:native)==nil,
                       "主题及自定义侧栏不铺设壁纸")
        }
        var noTint=customized
        noTint.wallpaperEffects=WallpaperEffects(strength:0)
        try verify(WallpaperScene.spanning(noTint,image:poster,video:nil,size:bounds,style:native)==nil,
                   "零取色强度不铺设侧栏壁纸")
        print("PASS modern default backdrop and empty, cleared, missing and selected wallpaper")
        for position in WallpaperPosition.allCases {
            let scene = WallpaperScene(picture:poster,texture:poster,size:bounds,fit:.positioned,opacity:1,blur:0,
                                       identity:"test",position:position)
            try verify(scene.layout.anchor == position.alignment && scene.layout.frame.width == 900,"九宫格定位")
        }
        let url = base.appendingPathComponent("silent.mov")
        try await VideoWallpaperChecks.makeSilentMovie(url)
        let video = try await VideoWallpaper(url:url,motion:true)
        try verify(WallpaperScene.spanning(customized,image:poster,video:video,size:bounds,style:native)==nil,
                   "播放视频时保留单一视频图层")
        let scene = WallpaperScene(picture:video.poster,texture:video.poster,size:bounds,fit:.tile,
                                   opacity:1,blur:0,identity:"video",player:video.player)
        try verify(scene.layout.tile != nil && !WallpaperPalette.samples(video.poster).isEmpty,"视频首帧与平铺")
        player.play()
        try verify(try player.renderSilence(1024),"视频和静音播放图共同工作")
        let view = NSHostingView(rootView:scene.layer(false))
        view.frame=CGRect(origin:.zero,size:bounds)
        view.layoutSubtreeIfNeeded()
        try verify(player.showingSpectrum && video.player?.rate == 0 && video.player?.isMuted == true,"无可见窗口时视频不启动")
        player.pause()
    }
}
