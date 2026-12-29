// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit
import UniformTypeIdentifiers

extension WorkbenchStore {
    func wallpaperValue<T>(_ key:WritableKeyPath<WallpaperEffects,T>)->Binding<T> {
        Binding(get:{(self.settings.wallpaperEffects ?? WallpaperEffects())[keyPath:key]},set:{value in
            var settings = self.settings.wallpaperEffects ?? WallpaperEffects()
            settings[keyPath:key] = value
            self.settings.wallpaperEffects = settings
        })
    }
}

struct WallpaperAnchorPicker:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @Namespace private var placement
    var body:some View {
        let position = store.wallpaperValue(\.position)
        let anchor = NativeText.localized(position.wrappedValue.title)
        SettingsRow(title:"壁纸定位",note:NativeText.format("按原比例显示，优先保留{0}区域。",anchor.lowercased())) {
            VStack(spacing:3) {
                ForEach(0..<3,id:\.self) {row in
                    HStack(spacing:3) {
                        ForEach(0..<3,id:\.self) {column in
                            let point = WallpaperPosition.allCases[row*3+column]
                            let chosen = position.wrappedValue == point
                            Button {withAnimation(style.spring){position.wrappedValue = point}} label:{
                                ZStack {
                                    RoundedRectangle(cornerRadius:5).fill(style.selection)
                                    if chosen {
                                        RoundedRectangle(cornerRadius:5).fill(style.ink)
                                            .matchedGeometryEffect(id:"focus",in:placement)
                                    }
                                    Circle().fill(chosen ? style.paper:style.ink.opacity(0.56)).frame(width:6,height:6)
                                }.frame(width:34,height:24).contentShape(Rectangle())
                            }.buttonStyle(Feedback()).help(NativeText.localized(point.title))
                                .accessibilityLabel(NativeText.localized(point.title)).accessibilityAddTraits(chosen ? .isSelected:[])
                        }
                    }
                }
            }.padding(5).overlay(RoundedRectangle(cornerRadius:8).strokeBorder(style.border))
        }
    }
}

struct WallpaperColorControls:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @Environment(\.wallpaperScene) private var scene
    let spectrum:Bool
    private var source:Binding<WallpaperEffects.Tint> {
        if spectrum {return store.wallpaperValue(\.spectrum)}
        return store.wallpaperValue(\.rail)
    }
    private var custom:Binding<Color> {
        Binding(get:{source.wrappedValue.custom.color},set:{color in
            source.wrappedValue.custom = WallpaperPalette.tone(NSColor(color))
        })
    }

    var body:some View {
        let options = source
        SettingsGroup(title:spectrum ? "音频可视化配色":"导航栏配色") {
            SettingsRow(title:"颜色来源",note:"可从当前图片或视频首帧自动提取配色。") {
                GlassChoice(title:"颜色来源",selection:options.source,values:WallpaperEffects.Tint.Source.allCases){$0.title}
            }
            if options.wrappedValue.source == .wallpaper {
                let palette = WallpaperPalette.samples(scene?.picture)
                Divider()
                SettingsRow(title:"壁纸颜色",note:palette.isEmpty ? "选择图片或视频后可从壁纸取色。":"首项为主色。更换壁纸后重新取色。") {
                    HStack(spacing:7) {
                        ForEach(Array(palette.enumerated()),id:\.offset) {index,tone in
                            let chosen = options.wrappedValue.swatch == index ||
                                !palette.indices.contains(options.wrappedValue.swatch) && index==0
                            Button {withAnimation(style.fade){options.wrappedValue.swatch = index}} label:{
                                Circle().fill(tone.color).frame(width:24,height:24)
                                    .overlay(Circle().strokeBorder(style.border)).padding(2)
                                    .overlay(Circle().strokeBorder(chosen ? style.ink:Color.clear,lineWidth:1.5))
                            }.buttonStyle(Feedback()).help(tone.hex)
                                .accessibilityLabel(tone.hex).accessibilityAddTraits(chosen ? .isSelected:[])
                        }
                    }
                }
            } else if options.wrappedValue.source == .custom {
                Divider()
                SettingsRow(title:"自定义颜色") {
                    Text(options.wrappedValue.custom.hex).monospacedDigit().textSelection(.enabled)
                    ColorPicker("自定义颜色",selection:custom,supportsOpacity:false).labelsHidden()
                }
            }
            if !spectrum {
                Divider()
                let strength = store.wallpaperValue(\.strength)
                SettingsRow(title:"染色强度",note:"在主题原色与所选颜色之间调整。") {
                    SettingsSlider(title:"导航栏染色强度",value:strength,step:0.01,
                                   display:strength.wrappedValue.formatted(.percent.precision(.fractionLength(0))))
                        .frame(width:230).disabled(options.wrappedValue.source == .theme)
                }
            }
        }
    }
}

struct BackgroundMusicSettings:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @Environment(\.colorSchemeContrast) private var contrast
    @State private var clearing = false
    @State private var selecting = false
    @State private var expanded = false
    private var tracks:[MusicTrack] {store.musicOptions.tracks}

    private func binding<T>(_ key:WritableKeyPath<MusicPreferences,T>)->Binding<T> {
        Binding(get:{store.musicOptions[keyPath:key]},set:{value in store.changeMusic{$0[keyPath:key] = value}})
    }
    private var note:String {
        if store.settings.visualPreset == .performance {return "性能模式已暂停频谱绘制。"}
        if !style.motion {return "当前动画或辅助功能设置已暂停频谱绘制。"}
        return "仅分析播放列表中的音频，不读取麦克风或系统声音。"
    }

    var body:some View {
        SettingsGroup(title:tracks.isEmpty ? "背景音乐":"背景音乐（\(tracks.count) 首）") {
            SettingsRow(title:"本地播放列表",note:"支持 MP3、M4A、FLAC、WAV、AIFF 等本地音频。") {
                Action(title:"添加音频…",symbol:"plus",run:pick).disabled(store.preview || selecting)
            }
            if !tracks.isEmpty {
                HStack(spacing:9) {
                    Action(title:expanded ? "收起列表":"播放列表",symbol:"list.bullet") {
                        withAnimation(style.spring){expanded.toggle()}
                    }
                    Action(title:"重新读取",symbol:"arrow.clockwise"){store.musicPlayer.reload()}
                    Action(title:"清空列表",tone:.danger){clearing = true}
                }.padding(.bottom,12).disabled(store.preview)
                if expanded {
                    MusicListEditor(player:store.musicPlayer)
                        .transition(style.motion ? .opacity.combined(with:.offset(y:-7)):.identity)
                }
            }
            Divider()
            SettingsRow(title:"音量",note:"只调整启动器的背景音乐。") {
                SettingsSlider(title:"背景音乐音量",value:binding(\.volume),step:0.001,
                               display:store.musicOptions.volume.formatted(.percent.precision(.fractionLength(0...1))))
                    .frame(width:232)
            }
            Divider()
            SettingsRow(title:"播放顺序") {
                GlassChoice(title:"播放顺序",selection:binding(\.mode),values:MusicPreferences.Mode.allCases){$0.title}
            }
            Divider()
            SettingsRow(title:"随启动器自动播放",note:"下次打开启动器时，从播放列表开始播放。") {
                Toggle("自动播放",isOn:binding(\.automatic)).labelsHidden().toggleStyle(GlassSwitch())
            }
            Divider()
            SettingsRow(title:"游戏启动与退出") {
                GlassChoice(title:"游戏期间的播放策略",selection:binding(\.game),values:MusicPreferences.GamePolicy.allCases){$0.title}
            }
            Divider()
            SettingsRow(title:"音频可视化",note:note) {
                Toggle("音频可视化",isOn:style.motion ? binding(\.visualize):.constant(false))
                    .labelsHidden().toggleStyle(GlassSwitch()).disabled(!style.motion)
            }
            Divider()
            SettingsRow(title:"可视化样式") {
                WorkbenchSegments(title:"可视化样式",selection:binding(\.style),entries:[
                    (MusicPreferences.SpectrumStyle.bars,"柱状"),(.line,"线式")])
                    .frame(width:162).disabled(!style.motion || !store.musicOptions.visualize)
            }
        }.alert("清空背景音乐列表？",isPresented:$clearing) {
            Button("取消",role:.cancel){}
            Button("清空列表",role:.destructive){store.changeMusic{$0.tracks = []}}
        } message:{Text("仅移除播放列表中的引用，原音频文件会保留。")}
        if style.motion && store.musicOptions.visualize {
            WallpaperColorControls(spectrum:true).disabled(contrast == .increased)
        }
    }

    private func pick() {
        guard !store.preview,!selecting else {return}
        let dialog = NSOpenPanel()
        dialog.title = NativeText.localized("选择背景音乐")
        dialog.message = NativeText.localized("只使用所选的本地音频，最多保留 512 首。")
        dialog.allowsMultipleSelection = true
        dialog.resolvesAliases = false
        dialog.allowedContentTypes = MusicTrack.extensions.compactMap{UTType(filenameExtension:$0)}
        guard dialog.runModal() == .OK,!dialog.urls.isEmpty else {return}
        let urls = dialog.urls
        selecting = true
        Task {
            defer {selecting = false}
            let chosen = await Task.detached(priority:.userInitiated) {
                urls.prefix(512).compactMap{try? MusicTrack(selected:$0)}
            }.value
            var added = 0
            store.changeMusic {options in
                for item in chosen where !options.tracks.contains(where:{$0.id == item.id}) {
                    options.tracks.removeAll{$0.path == item.path}
                    if options.tracks.count>=512 {break}
                    options.tracks.append(item)
                    added += 1
                }
            }
            expanded = added>0 || expanded
            store.show(added == urls.count ? "已添加 \(added) 首背景音乐":"已添加 \(added) 首，跳过 \(urls.count-added) 个重复、无效或超出上限的项目。")
        }
    }
}

private struct MusicListEditor:View {
    @EnvironmentObject private var store:WorkbenchStore
    @ObservedObject var player:BackgroundMusicPlayer
    private var tracks:[MusicTrack] {store.musicOptions.tracks}
    var body:some View {
        VStack(alignment:.leading,spacing:8) {
            if let message = player.error {Label(message,systemImage:"info.circle").font(.caption).textSelection(.enabled)}
            ScrollView {
                LazyVStack(spacing:4) {
                    ForEach(Array(tracks.enumerated()),id:\.element.id) {index,item in
                        let active = player.current?.id == item.id
                        InstanceFileRow(selected:active) {
                            IconAction(symbol:active && player.playing ? "pause.fill":"play.fill",help:"播放或暂停",size:28) {
                                player.choose(item)
                            }
                            Text(item.title).lineLimit(1).truncationMode(.middle).help(item.path)
                            Spacer()
                            if player.failed.contains(item.id) {Image(systemName:"exclamationmark.circle").foregroundStyle(.orange)}
                            IconAction(symbol:"chevron.up",help:"上移",size:26){move(item,-1)}.disabled(index==0)
                            IconAction(symbol:"chevron.down",help:"下移",size:26){move(item,1)}.disabled(index==tracks.count-1)
                            IconAction(symbol:"folder",help:"在访达中显示",size:26){
                                if item.available {NSWorkspace.shared.activateFileViewerSelecting([item.url])}
                                else {store.show("原文件已移动或替换。")}
                            }
                            IconAction(symbol:"xmark",help:"移出播放列表",size:26){
                                store.changeMusic{$0.tracks.removeAll{$0.id == item.id}}
                            }
                        }
                    }
                }
            }.frame(height:min(245,CGFloat(tracks.count)*49))
        }.padding(.bottom,12).disabled(store.preview)
    }
    private func move(_ item:MusicTrack,_ step:Int) {
        store.changeMusic {options in
            guard let index = options.tracks.firstIndex(of:item),options.tracks.indices.contains(index+step) else {return}
            options.tracks.swapAt(index,index+step)
        }
    }
}
