// SPDX-License-Identifier: MPL-2.0
import AVFoundation
import SwiftUI

// This graph has one file player and no input node. Only the player's gain is
// changed. Offline rendering is also used by regression tests on silent files.
private final class MusicOutput {
    private let engine = AVAudioEngine()
    private let node = AVAudioPlayerNode()
    private let offline:Bool
    private let file:MusicFile
    private var start:Double = 0
    private var observing:NSObjectProtocol?
    private var tapped = false

    var position:Double {
        // Before the first render quantum the engine can return a non-nil
        // AVAudioTime without either clock. AVAudioPlayerNode rejects it.
        guard let render = node.lastRenderTime,render.isSampleTimeValid || render.isHostTimeValid,
              let time = node.playerTime(forNodeTime:render),time.isSampleTimeValid,time.sampleRate>0 else {return start}
        return min(file.duration,start+max(0,Double(time.sampleTime)/time.sampleRate))
    }
    var running:Bool {engine.isRunning && node.isPlaying}
    func setVolume(_ value:Double) {node.volume = Float(max(0,min(1,value)))}

    init(file:MusicFile,samples:MusicSamples,offline:Bool)throws {
        self.file = file
        self.offline = offline
        let format = file.file.processingFormat
        engine.attach(node)
        engine.connect(node,to:engine.mainMixerNode,format:format)
        if offline {try engine.enableManualRenderingMode(.offline,format:format,maximumFrameCount:2048)}
        node.installTap(onBus:0,bufferSize:1024,format:nil){buffer,_ in samples.accept(buffer)}
        tapped = true
    }
    func begin(at time:Double,volume:Double,complete:@escaping @Sendable ()->Void,
               interrupted:@escaping @Sendable ()->Void)throws {
        let rate = file.file.processingFormat.sampleRate
        let first = min(file.file.length-1,AVAudioFramePosition(max(0,min(file.duration,time))*rate))
        start = Double(first)/rate
        setVolume(volume)
        engine.prepare()
        try engine.start()
        node.scheduleSegment(file.file,startingFrame:first,frameCount:AVAudioFrameCount(file.file.length-first),at:nil,
                             completionCallbackType:.dataPlayedBack){_ in complete()}
        node.play()
        observing = NotificationCenter.default.addObserver(forName:.AVAudioEngineConfigurationChange,
            object:engine,queue:.main){_ in interrupted()}
    }
    func stop() {
        if let observing {NotificationCenter.default.removeObserver(observing)}
        observing = nil
        if tapped {node.removeTap(onBus:0);tapped = false}
        node.stop()
        engine.stop()
    }
    deinit {stop()}

    #if WORKBENCH_CHECKS
    func renderSilence(_ frames:AVAudioFrameCount)throws -> Bool {
        guard offline,frames<=engine.manualRenderingMaximumFrameCount,
              let buffer = AVAudioPCMBuffer(pcmFormat:engine.manualRenderingFormat,frameCapacity:frames)
        else {throw WorkbenchError("需要离线渲染。")}
        for _ in 0..<8 {
            let status = try engine.renderOffline(frames,to:buffer)
            if status == .cannotDoInCurrentContext {continue}
            guard status == .success,let data = buffer.floatChannelData else {return false}
            for channel in 0..<Int(buffer.format.channelCount) {
                if !UnsafeBufferPointer(start:data[channel],count:Int(buffer.frameLength)).allSatisfy({$0==0}) {return false}
            }
            return buffer.frameLength == frames
        }
        return false
    }
    #endif
}

@MainActor final class BackgroundMusicPlayer:ObservableObject {
    enum State:Equatable {case idle,loading,paused,playing,failed}
    @Published private(set) var state:State = .idle
    @Published private(set) var current:MusicTrack?
    @Published private(set) var duration:Double = 0
    @Published private(set) var elapsed:Double = 0
    @Published private(set) var error:String?
    @Published private(set) var failed:Set<String> = []
    @Published private(set) var visible = false
    let samples = MusicSamples()
    private(set) var queue = MusicQueue()
    private var preferences = MusicPreferences()
    private var prepared:MusicFile?
    private var generation = UUID()
    private var loading:Task<Void,Never>?
    private var clock:Task<Void,Never>?
    private var output:MusicOutput?
    private var started = false
    private var gameActive = false
    private var motion = false
    private var pendingPlay = false
    private let offline:Bool
    var playing:Bool {state == .playing}
    var progress:Double {duration>0 ? min(1,max(0,elapsed/duration)):0}
    var showingSpectrum:Bool {visible && motion && preferences.visualize && playing}

    init(offline:Bool = false) {self.offline = offline}
    deinit {loading?.cancel();clock?.cancel()}

    func configure(_ updated:MusicPreferences) {
        let first = !started
        started = true
        let old = preferences
        preferences = updated.normalized
        let stillPlaying = playing || pendingPlay
        if old.tracks != preferences.tracks || first {
            queue.replace(preferences.tracks)
            failed.formIntersection(Set(preferences.tracks.map(\.id)))
            if current != queue.current {
                if let next = queue.current {load(next,autoplay:first ? preferences.automatic:stillPlaying)}
                else {clear()}
            }
        }
        output?.setVolume(preferences.volume)
        samples.setEnabled(showingSpectrum)
    }
    func present(visible:Bool,motion:Bool) {
        if self.visible != visible {self.visible = visible}
        self.motion = motion
        samples.setEnabled(showingSpectrum)
        if visible && playing {startClock()} else {clock?.cancel();clock = nil}
    }
    func gameChanged(running:Bool) {
        guard running != gameActive else {return}
        gameActive = running
        switch preferences.game {
        case .unchanged:break
        case .playInGame:if running {play()} else {pause()}
        case .pauseInGame:if running {pause()} else {play()}
        }
    }

    private func invalidate() {
        generation = UUID()
        loading?.cancel();loading = nil
        clock?.cancel();clock = nil
        pendingPlay = false
        output?.stop()
        output = nil
        samples.setEnabled(false,reset:true)
    }
    private func clear() {
        invalidate()
        current = nil
        elapsed = 0;duration = 0
        prepared = nil
        error = nil
        failed.removeAll()
        state = .idle
    }

    private func load(_ item:MusicTrack,autoplay:Bool) {
        invalidate()
        queue.select(item)
        current = item
        elapsed = 0;duration = 0
        error = nil
        prepared = nil
        state = .loading
        pendingPlay = autoplay
        let ticket = generation
        loading = Task { [weak self] in
            do {
                let source = try await item.open()
                guard let self,!Task.isCancelled,self.generation == ticket else {return}
                self.prepared = source
                self.duration = source.duration
                self.failed.remove(item.id)
                self.state = .paused
                self.loading = nil
                let play = self.pendingPlay
                self.pendingPlay = false
                if play {self.play()}
            } catch {
                guard let self,!Task.isCancelled,self.generation == ticket else {return}
                self.fail(item,error:error)
            }
        }
    }
    private func fail(_ item:MusicTrack,error:Error) {
        let advance = pendingPlay
        invalidate()
        failed.insert(item.id)
        self.error = "无法播放「"+item.title+"」。"+error.localizedDescription
        state = .failed
        if advance,let next = queue.step(mode:preferences.mode,automatic:true,ignoring:failed) {load(next,autoplay:true)}
    }
    private func startClock() {
        clock?.cancel()
        guard playing,visible else {return}
        elapsed = output?.position ?? elapsed
        clock = Task { [weak self] in
            while !Task.isCancelled {
                do {try await Task.sleep(for:.milliseconds(180))} catch {return}
                guard let self,self.playing,self.visible,let output = self.output else {return}
                self.elapsed = output.position
            }
        }
    }

    func reload() {
        failed.removeAll()
        guard let current else {return}
        load(current,autoplay:playing || pendingPlay)
    }
    func choose(_ item:MusicTrack) {
        guard preferences.tracks.contains(item) else {return}
        if current == item && state != .failed {toggle();return}
        load(item,autoplay:true)
    }
    func next(previous:Bool = false) {
        guard let item = queue.step(mode:preferences.mode,previous:previous,ignoring:failed) else {return}
        load(item,autoplay:true)
    }
    private func ended(_ ticket:UUID) {
        guard ticket == generation,playing else {return}
        guard let next = queue.step(mode:preferences.mode,automatic:true,ignoring:failed) else {pause();return}
        load(next,autoplay:true)
    }
    func play() {
        guard !playing,let current else {return}
        if state == .loading {pendingPlay = true;return}
        guard let file = prepared,state != .failed else {load(current,autoplay:true);return}
        guard current.available else {fail(current,error:WorkbenchError("文件已移走，请重新选择。"));return}
        invalidate()
        let ticket = generation
        do {
            let playback = try MusicOutput(file:file,samples:samples,offline:offline)
            output = playback
            try playback.begin(at:elapsed>=duration ? 0:elapsed,volume:preferences.volume) { [weak self] in
                Task {@MainActor in self?.ended(ticket)}
            } interrupted:{ [weak self] in
                Task {@MainActor in
                    guard let self,self.generation == ticket,self.playing,self.output?.running == false else {return}
                    self.pause()
                    self.error = "音频输出设备已变化，点播放可继续。"
                }
            }
            error = nil
            state = .playing
            samples.setEnabled(showingSpectrum)
            startClock()
        } catch {fail(current,error:error)}
    }
    func pause() {
        pendingPlay = false
        guard playing else {return}
        elapsed = output?.position ?? elapsed
        invalidate()
        state = .paused
    }
    func toggle() {
        if playing || pendingPlay {pause()} else {play()}
    }
    func seek(_ fraction:Double) {
        guard fraction.isFinite,prepared != nil,duration>0 else {return}
        let resume = playing
        pause()
        elapsed = min(1,max(0,fraction))*duration
        if resume {play()}
    }
    func previewVolume(_ value:Double) {output?.setVolume(value)}

    #if WORKBENCH_CHECKS
    func renderSilence(_ frames:AVAudioFrameCount) throws -> Bool {
        guard let output else {throw WorkbenchError("没有正在离线渲染的音轨。")}
        return try output.renderSilence(frames)
    }
    func finishForTest() {ended(generation)}
    #endif
}
