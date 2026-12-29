// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

extension WorkbenchStore {
    var musicOptions:MusicPreferences {settings.music ?? MusicPreferences()}
    func changeMusic(_ mutate:(inout MusicPreferences)->Void) {
        var next = musicOptions
        mutate(&next)
        settings.music = next.normalized
        if !preview {musicPlayer.configure(next)}
    }
}

// Report visibility independently of playback. Hiding a window stops the
// display clock and FFT, never the user's music. Outside clicks pass through.
private struct MusicWindowProbe:NSViewRepresentable {
    let outside:(()->Void)?
    let visible:(Bool)->Void
    final class Probe:NSView {
        var outside:(()->Void)? {didSet {updateMonitor()}}
        var visible:((Bool)->Void)?
        private var monitor:Any?
        override func hitTest(_ point:NSPoint)->NSView? {nil}

        func updateMonitor() {
            if outside == nil || window == nil {
                if let monitor {NSEvent.removeMonitor(monitor);self.monitor = nil}
                return
            }
            guard monitor == nil else {return}
            monitor = NSEvent.addLocalMonitorForEvents(matching:[.leftMouseDown,.rightMouseDown]){ [weak self] event in
                if let self,event.window === self.window,!self.bounds.contains(self.convert(event.locationInWindow,from:nil)) {
                    self.outside?()
                }
                return event
            }
        }
        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            NotificationCenter.default.removeObserver(self)
            if let window {
                NotificationCenter.default.addObserver(self,selector:#selector(reportVisibility),
                    name:NSWindow.didChangeOcclusionStateNotification,object:window)
            }
            updateMonitor()
            reportVisibility()
        }
        @objc private func reportVisibility() {
            DispatchQueue.main.async { [weak self] in
                guard let self else {return}
                self.visible?(self.window?.occlusionState.contains(.visible) == true && self.window?.isMiniaturized == false)
            }
        }
    }

    func makeNSView(context:Context)->Probe {Probe(frame:.zero)}
    func updateNSView(_ view:Probe,context:Context) {view.visible = visible;view.outside = outside}
    static func dismantleNSView(_ view:Probe,coordinator:()) {view.outside = nil;view.visible = nil}
}

struct MusicDockHost:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var homeMinimized = false
    @State private var awayExpanded = false
    @State private var list = false
    @State private var visible = false
    private var home:Bool {store.nav.page == .home}
    private var active:Bool {!store.musicOptions.tracks.isEmpty && !store.nav.accountsVisible}
    private var expanded:Bool {active && (home ? !homeMinimized:awayExpanded)}
    private var playingGame:Bool {store.gameReady && store.running != nil}

    private func fold(_ value:Bool) {
        if home {homeMinimized = value} else {awayExpanded = !value}
        if value {list = false}
    }
    private func outside() {
        list = false
        if !home {awayExpanded = false}
    }
    private func present() {
        store.musicPlayer.present(visible:visible && !store.nav.accountsVisible,motion:style.motion)
    }
    var body:some View {
        ZStack(alignment:.bottomTrailing) {
            FloatingActions()
                .padding(.bottom,expanded ? 110:active ? 58:0)
                .padding(.trailing,list && expanded ? 254:0)
            if active {
                MusicCapsule(player:store.musicPlayer,expanded:expanded,showList:$list,fold:fold)
                    .background(MusicWindowProbe(outside:list || !home && expanded ? outside:nil,visible:{value in
                        visible = value
                        store.musicPlayer.present(visible:value && !store.nav.accountsVisible,motion:style.motion)
                    }))
                    .padding(.trailing,expanded ? 2:24)
                    .padding(.bottom,expanded ? 2:43)
                    .transition(style.motion ? .scale(scale:0.78,anchor:.bottomTrailing).combined(with:.opacity):.identity)
            }
        }
        .animation(style.spring,value:expanded)
        .animation(style.spring,value:active)
        .animation(style.spring,value:list)
        .onAppear {
            if !store.preview {
                store.musicPlayer.configure(store.musicOptions)
                store.musicPlayer.gameChanged(running:playingGame)
            }
        }
        .onChange(of:store.settings.music){_ in if !store.preview {store.musicPlayer.configure(store.musicOptions)}}
        .onChange(of:store.nav.page){_ in list = false;awayExpanded = false}
        .onChange(of:store.nav.accountsVisible){_ in list = false;awayExpanded = false;present()}
        .onChange(of:style.motion){_ in present()}
        .onChange(of:active){show in if !show {visible = false;list = false;present()}}
        .onChange(of:playingGame){value in if !store.preview {store.musicPlayer.gameChanged(running:value)}}
        .onDisappear {store.musicPlayer.present(visible:false,motion:false)}
    }
}

struct MusicSlider:View {
    @Environment(\.workbench) private var style
    @State private var hover = false
    @State private var drag:Double?
    let label:String
    let value:Double
    var preview:((Double)->Void)?
    let commit:(Double)->Void

    private var current:Double {min(1,max(0,drag ?? value))}
    var body:some View {
        GeometryReader {frame in
            let width = max(1,frame.size.width-10)
            let position = width*current
            ZStack(alignment:.leading) {
                Capsule().fill(style.ink.opacity(0.2)).frame(height:3.5)
                Capsule().fill(style.ink).frame(width:position+5,height:3.5)
                Circle().fill(style.ink).frame(width:10,height:10)
                    .scaleEffect(drag != nil ? 1.18:hover ? 1:0.65)
                    .offset(x:position)
            }.frame(maxWidth:.infinity,maxHeight:.infinity,alignment:.leading)
                .contentShape(Rectangle())
                .onHover{hover = $0}
                .animation(style.spring,value:hover)
                .gesture(DragGesture(minimumDistance:0).onChanged {event in
                    let fraction = min(1,max(0,(event.location.x-5)/width))
                    drag = fraction
                    preview?(fraction)
                }.onEnded {event in
                    let fraction = min(1,max(0,(event.location.x-5)/width))
                    drag = nil
                    commit(fraction)
                })
        }.frame(height:19)
            .accessibilityElement().accessibilityLabel(label)
            .accessibilityValue(current.formatted(.percent.precision(.fractionLength(0))))
            .accessibilityAdjustableAction {direction in
                commit(min(1,max(0,current+(direction == .increment ? 0.05 : -0.05))))
            }
    }
}

private struct MusicCapsule:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @ObservedObject var player:BackgroundMusicPlayer
    let expanded:Bool
    @Binding var showList:Bool
    let fold:(Bool)->Void
    @State private var seeking:Double?
    private var tracks:[MusicTrack] {store.musicOptions.tracks}
    private var position:String {
        guard let index = player.queue.index else {return "准备播放"}
        return "第 \(index+1) 首 · 共 \(tracks.count) 首"
    }
    private func time(_ value:Double)->String {
        let seconds = max(0,Int(value))
        if seconds<3600 {return String(format:"%d:%02d",seconds/60,seconds%60)}
        return String(format:"%d:%02d:%02d",seconds/3600,(seconds/60)%60,seconds%60)
    }
    var body:some View {
        Group {
            if expanded {
                VStack(alignment:.trailing,spacing:8) {
                    if showList {
                        playlist.transition(style.motion ? .opacity.combined(with:.scale(scale:0.94,anchor:.bottom))
                            .combined(with:.offset(y:8)):.identity)
                    }
                    dock
                }.transition(style.motion ? .scale(scale:0.86,anchor:.bottomTrailing).combined(with:.opacity):.identity)
            } else {
                Button {fold(false)} label:{
                    ZStack {
                        Image(systemName:"music.note").font(.system(size:18,weight:.medium))
                        Circle().trim(from:0,to:player.progress).stroke(style.ink,style:StrokeStyle(lineWidth:2,lineCap:.round))
                            .rotationEffect(.degrees(-90)).padding(2)
                    }.frame(width:46,height:46).frosted(rail:true,radius:23).contentShape(Circle())
                }.buttonStyle(Feedback()).help(player.current?.title ?? NativeText.localized("打开播放器")).accessibilityLabel("展开背景音乐")
                    .contextMenu {
                        Button(player.playing ? "暂停":"播放",action:player.toggle)
                        Button("上一首"){player.next(previous:true)}
                        Button("下一首"){player.next()}
                    }
            }
        }.onChange(of:player.current?.id){_ in seeking = nil}
    }

    private var dock:some View {
        let mode = store.musicOptions.mode
        return VStack(spacing:4) {
            HStack(spacing:10) {
                Button {showList.toggle()} label:{
                    ZStack {
                        Circle().fill(style.ink.opacity(0.11))
                        Circle().trim(from:0,to:player.progress)
                            .stroke(style.ink,style:StrokeStyle(lineWidth:2.2,lineCap:.round)).rotationEffect(.degrees(-90))
                        Image(systemName:"music.note").font(.system(size:17,weight:.medium))
                    }.frame(width:40,height:40).contentShape(Circle())
                }.buttonStyle(Feedback()).accessibilityLabel("播放列表与音量")
                VStack(alignment:.leading,spacing:4) {
                    Text(player.current?.title ?? tracks.first?.title ?? NativeText.localized("背景音乐"))
                        .font(.system(size:13,weight:.semibold)).lineLimit(1).truncationMode(.middle)
                    Text(player.error != nil ? "播放失败，展开列表查看" : player.state == .loading ? "正在读取…":position)
                        .font(.system(size:11)).opacity(0.76).lineLimit(1)
                }.frame(maxWidth:.infinity,alignment:.leading)
            }.padding(.horizontal,6)
            HStack(spacing:5) {
                Text(time(seeking.map{$0*player.duration} ?? player.elapsed))
                MusicSlider(label:"播放进度",value:player.progress,preview:{seeking = $0}) {value in
                    seeking = nil
                    player.seek(value)
                }.disabled(player.duration<=0)
                Text(time(player.duration))
            }.font(.system(size:10.5)).monospacedDigit().padding(.horizontal,6)
            HStack(spacing:4) {
                IconAction(symbol:mode.symbol,help:mode.title+"，切换到"+mode.next.title,size:32) {
                    store.changeMusic{$0.mode = mode.next}
                }
                Spacer(minLength:0)
                IconAction(symbol:"backward.end.fill",help:"上一首",size:32){player.next(previous:true)}
                Button(action:player.toggle) {
                    Image(systemName:player.playing ? "pause.fill":"play.fill")
                        .font(.system(size:15)).foregroundStyle(style.paper)
                        .frame(width:34,height:34).background(style.ink,in:Circle()).contentShape(Circle())
                }.buttonStyle(Feedback()).help(player.playing ? "暂停":"播放")
                    .accessibilityLabel(player.playing ? "暂停":"播放")
                IconAction(symbol:"forward.end.fill",help:"下一首",size:32){player.next()}
                Spacer(minLength:0)
                IconAction(symbol:"list.bullet",help:"播放列表",active:showList,size:32){showList.toggle()}
                IconAction(symbol:"chevron.down",help:"最小化播放器",size:29){fold(true)}
            }
        }.frame(width:242).padding(10).frosted(rail:true,radius:14)
            .shadow(color:.black.opacity(0.12),radius:9,y:3)
    }

    private var playlist:some View {
        VStack(alignment:.leading,spacing:8) {
            HStack {
                Text("播放列表（\(tracks.count)）").font(.system(size:12,weight:.semibold))
                Spacer()
                IconAction(symbol:"gearshape",help:"背景音乐设置",size:26) {
                    showList = false
                    store.nav.push(.settings(.appearance))
                }
            }
            HStack(spacing:8) {
                Image(systemName:store.musicOptions.volume>0 ? "speaker.wave.2":"speaker.slash")
                MusicSlider(label:"音乐音量",value:store.musicOptions.volume,preview:player.previewVolume) {value in
                    store.changeMusic{$0.volume = value}
                }
                Text(store.musicOptions.volume.formatted(.percent.precision(.fractionLength(0))))
                    .font(.caption).monospacedDigit()
            }
            if let error = player.error {
                Text(error).font(.caption).foregroundStyle(.orange).lineLimit(3).help(error)
            }
            ScrollViewReader {proxy in
                ScrollView {
                    LazyVStack(spacing:2) {
                        ForEach(tracks) {item in
                            let selected = player.current?.id == item.id
                            Button {player.choose(item)} label:{
                                HStack(spacing:7) {
                                    if selected || player.failed.contains(item.id) {
                                        Image(systemName:player.failed.contains(item.id) ? "exclamationmark.circle":player.playing ? "music.note":"pause.fill")
                                    }
                                    Text(item.title).lineLimit(1).truncationMode(.middle)
                                }.padding(.horizontal,8).frame(maxWidth:.infinity,minHeight:30,alignment:.leading)
                                    .background(selected ? style.selection:Color.clear,in:RoundedRectangle(cornerRadius:7))
                                    .contentShape(Rectangle())
                            }.buttonStyle(Feedback()).id(item.id).help(item.title)
                        }
                    }
                }.frame(height:min(205,CGFloat(tracks.count)*32))
                    .onAppear{if let id = player.current?.id {proxy.scrollTo(id,anchor:.center)}}
                    .onChange(of:player.current?.id){if let id = $0 {proxy.scrollTo(id,anchor:.center)}}
            }
        }.frame(width:238).padding(12).frosted(rail:true,radius:14)
    }
}
