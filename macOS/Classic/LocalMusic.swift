// SPDX-License-Identifier: MPL-2.0
// Only files placed in PCL/Musics by the user. No media bundled, fetched or supplied by this port.
import Foundation
import SwiftUI
import AVFoundation

@MainActor final class LocalMusic:NSObject,ObservableObject,AVAudioPlayerDelegate {
    @Published var current = ""
    @Published var playing = false
    @Published var files = [URL]()
    var random = false
    var volume:Double = 0.5 {didSet{player?.volume = Float(volume)}}
    private var player:AVAudioPlayer?
    func refresh(_ layout:Layout,_ preferences:Preferences) {
        volume = preferences.musicVolume
        random = preferences.randomMusic
        let dir = try? layout.home.confined("PCL/Musics")
        files = (dir?.children() ?? []).filter{
            !$0.isLink && !$0.folder && ["mp3","wav","m4a","aac","aif","aiff","flac"].contains($0.pathExtension.lowercased())
        }.sorted{$0.leaf.localizedStandardCompare($1.leaf) == .orderedAscending}
        if let path = player?.url,!files.contains(path){pause();player = nil;current = ""}
    }
    func next(){
        guard !files.isEmpty else {return}
        let next = (files.firstIndex{file in file == player?.url} ?? -1)+1
        let chosen = random ? (files.filter{$0 != player?.url}.randomElement() ?? files[0]):files[next%files.count]
        guard !chosen.isLink,let loaded = try? AVAudioPlayer(contentsOf:chosen) else {pause();return}
        player?.stop();player = loaded;loaded.delegate = self
        loaded.volume = Float(volume);current = chosen.deletingPathExtension().leaf;playing = loaded.play()
    }
    func play(){if let player {playing = player.play()} else {next()}}
    func pause(){player?.pause();playing = false}
    func game(_ running:Bool,mode:Int){
        if mode == 1 {running ? play():pause()}
        if mode == 2 {running ? pause():play()}
    }
    nonisolated func audioPlayerDidFinishPlaying(_ player:AVAudioPlayer,successfully flag:Bool){
        Task { @MainActor [weak self] in
            if flag {self?.next()} else {self?.pause()}
        }
    }
}
struct LocalMusicSection:View {
    @EnvironmentObject var desk:Desk
    var body:some View {LocalControls(music:desk.music)}
    private struct LocalControls:View {
        @EnvironmentObject var desk:Desk
        @ObservedObject var music:LocalMusic
        let page = "PageSetupUI"
        var body:some View {
            ClassicGroup(classic.title(page,"CardMusic","背景音乐")){
                VStack(alignment:.leading,spacing:10){
                    FieldLine(name:"音量"){
                        Slider(value:$desk.prefs.musicVolume,in:0...1).onChange(of:desk.prefs.musicVolume){music.volume = $0}
                        Text("\(Int(desk.prefs.musicVolume*100))%").frame(width:42)
                    }
                    LFCheck(title:classic.title(page,"CheckMusicRandom","随机播放"),on:$desk.prefs.randomMusic).onChange(of:desk.prefs.randomMusic){music.random = $0}
                    LFCheck(title:classic.title(page,"CheckMusicAuto","打开启动器自动开始播放"),on:$desk.prefs.musicOnStart)
                    ForEach(1...2,id:\.self){i in
                        LFCheck(title:classic.title(page,i == 1 ? "CheckMusicStart":"CheckMusicStop"),on:Binding(get:{desk.prefs.musicMode == i},set:{desk.prefs.musicMode = $0 ? i:0}))
                    }
                    HStack {
                        ActionButton("打开文件夹"){desk.orReport{desk.openFolder(try desk.layout.home.confined("PCL/Musics"))}}
                        ActionButton("刷新背景音乐"){music.refresh(desk.layout,desk.prefs);desk.notify("已找到 \(music.files.count) 个音乐文件。")}
                        if !music.files.isEmpty {
                            GlyphButton(music.playing ? "pause.fill":"play.fill",music.playing ? "暂停":"播放"){music.playing ? music.pause():music.play()}
                            GlyphButton("forward.end.fill","下一首"){music.next()}
                            Text(music.current).lineLimit(1)
                        }
                    }
                }.padding(.horizontal,15).padding(.bottom,6)
            }
        }
    }
}
