// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import UniformTypeIdentifiers

struct AppearancePage:View {
    @EnvironmentObject var desk:Desk
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency
    @Environment(\.colorSchemeContrast) private var contrast
    let page = "PageSetupUI"
    var p:Palette {Palette(light:desk.isLight)}
    let fits = ["自动","平铺","居中","拉伸","左上 (保持长宽比)","左中 (保持长宽比)","左下 (保持长宽比)","中上 (保持长宽比)","居中 (保持长宽比)","中下 (保持长宽比)","右上 (保持长宽比)","右中 (保持长宽比)","右下 (保持长宽比)"]
    var body:some View {
        LFScroll {
            LFCard("界面样式"){
                HStack(spacing:14){
                    shell(modern:true)
                    shell(modern:false)
                }
            }
            LFCard(classic.title(page,"CardLauncher","基础")){
                VStack(alignment:.leading,spacing:7){
                    if desk.prefs.modern {workbenchPreferences} else {
                    FieldLine(name:"外观主题"){
                        Picker("外观主题",selection:$desk.prefs.light){
                            Text("浅色").tag(true);Text("深色").tag(false)
                        }.labelsHidden().pickerStyle(.radioGroup).horizontalRadioGroupLayout()
                    }
                    dial("窗口不透明度",$desk.prefs.windowOpacity,400...1000)
                    dial("面板不透明度",$desk.prefs.uiPanelOpacity,0...1000)
                    LFCheck(title:"跳过关闭动画",on:$desk.prefs.reduceClosing)
                    glassPreference
                    }
                    Text("想要使用自定义主题和使用其他颜色主题？请前往赞助，获取官方快照版").font(.system(size:12)).foregroundStyle(p.muted).padding(.top,5)
                    ActionButton(classic.title(page,"BtnOfficialTheme","获取官方快照版")){desk.openLink("https://meloong.com/afd/a/LTCat")}
                }
            }
            backgroundSection
            LocalMusicSection()
            ClassicGroup(classic.title(page,"CardLogo","标题栏")){
                VStack(alignment:.leading,spacing:10){
                    Picker("标题栏",selection:$desk.prefs.uiLogoType){
                        ForEach(0..<4,id:\.self){i in Text(classic.title(page,"RadioLogoType\(i)",["无","默认","文本","图片"][i])).tag(i)}
                    }.labelsHidden().pickerStyle(.radioGroup).horizontalRadioGroupLayout()
                    if desk.prefs.uiLogoType == 2 {
                        FieldLine(name:"标题栏文本"){SearchBox(prompt:"",text:$desk.prefs.uiLogoText)}
                    }
                    if desk.prefs.uiLogoType == 3 {
                        HStack{
                            ActionButton("更改图片"){logo()}
                            ActionButton("清空图片"){desk.prefs.uiCustomLogo = "";desk.prefs.uiLogoType = 1}
                        }
                    }
                }.padding(.horizontal,15).padding(.bottom,6)
            }
            ClassicGroup(classic.title(page,"CardCustom","主页")){
                VStack(alignment:.leading,spacing:10){
                    LFCheck(title:classic.title(page,"CheckRecentWorlds","在首页显示最近游玩的存档"),on:$desk.prefs.showRecentWorlds)
                        .onChange(of:desk.prefs.showRecentWorlds){_ in desk.loadRecent()}
                    ActionButton("打开主页文件夹"){desk.orReport{desk.openFolder(try desk.layout.home.confined("PCL/Custom"))}}
                }.padding(.horizontal,15).padding(.bottom,6)
            }
            ClassicGroup(classic.title(page,"CardSwitch","功能隐藏")){
                FieldLine(name:"主页面",width:65){
                    ForEach([Screen.download,.favorites,.settings,.more]){tab in
                        LFCheck(title:tab.rawValue,on:Binding(get:{desk.prefs.hiddenTabs.contains(tab.rawValue)},set:{on in
                            if on {desk.prefs.hiddenTabs.insert(tab.rawValue)}else{desk.prefs.hiddenTabs.remove(tab.rawValue)}
                        }))
                    }
                }.padding(.horizontal,15)
            }
        }
    }
    private var glassPreference:some View {
        let restricted=reduceTransparency || contrast == .increased
        return HStack(spacing:14) {
            hint("macOS 原生毛玻璃",restricted
                ? "系统已启用降低透明度或增强对比度，毛玻璃暂时停用。"
                : "让侧栏透出窗后的色彩。调低背景图片不透明度，主区域也能看到毛玻璃效果。")
            Spacer()
            Toggle("macOS 原生毛玻璃",isOn:$desk.prefs.nativeGlass)
                .toggleStyle(.switch).labelsHidden().disabled(restricted)
        }.frame(minHeight:54)
    }
    private var workbenchPreferences:some View {
        VStack(alignment:.leading,spacing:12) {
            HStack {
                hint("外观主题","启动器使用浅色或深色界面。")
                Spacer()
                Picker("外观主题",selection:$desk.prefs.light) {
                    Text("浅色").tag(true);Text("深色").tag(false)
                }.labelsHidden().frame(maxWidth:216)
            }.frame(minHeight:51)
            Divider()
            glassPreference
            Divider()
            HStack {
                hint("跳过启动和关闭动画","启动时直接显示加载进度，退出时跳过关闭动画。经典界面也会跳过关闭动画。")
                Spacer()
                Toggle("跳过启动和关闭动画",isOn:$desk.prefs.reduceClosing).toggleStyle(.switch).labelsHidden()
            }.frame(minHeight:54)
            Divider()
            HStack {
                hint("面板不透明度","调低面板不透明度可透出更多背景色彩。文字和图标仍保持清晰。")
                Spacer()
                Slider(value:$desk.prefs.uiPanelOpacity,in:0...1000,step:10).frame(maxWidth:213)
                Text("\(Int(desk.prefs.uiPanelOpacity/10))%").monospacedDigit().frame(width:42,alignment:.trailing)
            }.frame(minHeight:54)
            Divider()
            dial("窗口不透明度",$desk.prefs.windowOpacity,400...1000)
        }.tint(GlassColors(light:desk.isLight).ink)
    }
    private func hint(_ title:String,_ caption:String) -> some View {
        VStack(alignment:.leading,spacing:3) {
            Text(title).font(.system(size:14))
            Text(caption).font(.system(size:12)).opacity(0.78).fixedSize(horizontal:false,vertical:true)
        }
    }
    func shell(modern:Bool)->some View {
        let selected=desk.prefs.modern==modern
        let glass=GlassColors(light:desk.isLight)
        let label=modern ? "现代工作台":"经典界面"
        return Button {desk.prefs.modern=modern} label:{
            VStack(alignment:.leading,spacing:5) {
                ShellThumbnail(modern:modern,ink:glass.ink)
                    .frame(maxWidth:.infinity).padding(.bottom,4)
                HStack(spacing:8) {
                    Text(label).font(.system(size:14,weight:.semibold))
                    if selected {
                        Text("正在使用").font(.system(size:11)).padding(.horizontal,7).padding(.vertical,2)
                            .overlay(Capsule().strokeBorder(glass.ink,lineWidth:0.8))
                    }
                }.lineLimit(1).frame(height:20)
                Text(modern ? "窄导航栏、磨砂面板与分栏布局":"顶部标题栏、左侧栏与卡片布局")
                    .font(.system(size:12)).lineLimit(1).minimumScaleFactor(0.82).opacity(0.82)
            }.frame(maxWidth:.infinity,alignment:.leading).padding(.horizontal,16).padding(.vertical,12)
                .foregroundStyle(glass.ink)
                .background(glass.card.opacity(selected ? 0.68:0.24),in:RoundedRectangle(cornerRadius:10))
                .overlay(RoundedRectangle(cornerRadius:10).strokeBorder(selected ? glass.ink:glass.stroke,lineWidth:1.3))
                .contentShape(Rectangle())
        }.buttonStyle(PressStyle()).accessibilityLabel(label).accessibilityValue(selected ? "正在使用":"可切换")
    }
    var backgroundSection:some View {
        ClassicGroup(classic.title(page,"CardBackground","背景图片"),expanded:true){
            VStack(alignment:.leading,spacing:6){
                FieldLine(name:"背景样式"){
                    Picker("背景样式",selection:$desk.prefs.uiBackgroundMode){
                        Text("现有背景").tag(0)
                        Text("纯色背景（随外观主题）").tag(1)
                    }.labelsHidden()
                }
                if desk.prefs.uiBackgroundMode == 0 {
                    FieldLine(name:"自适应方式"){
                        Picker("自适应方式",selection:$desk.prefs.backgroundFit){ForEach(fits.indices,id:\.self){Text(fits[$0]).tag($0)}}.labelsHidden()
                    }
                    dial("背景图片不透明度",desk.prefs.modern ? $desk.prefs.workbenchBackgroundOpacity:$desk.prefs.uiBackgroundOpacity,0...1000)
                    dial("背景模糊",$desk.prefs.uiBackgroundBlur,0...40)
                    HStack {
                        ActionButton("打开文件夹"){desk.orReport{desk.openFolder(try desk.layout.home.confined("PCL/Pictures"))}}
                        ActionButton("刷新背景图片"){desk.refreshPicture()}
                        ActionButton("更改图片"){desk.chooseImage()}
                        if !desk.prefs.wallpaper.isEmpty {ActionButton("清空背景图片"){desk.prefs.wallpaper = ""}}
                    }
                }
            }.padding(.horizontal,15).padding(.bottom,6)
        }
    }
    func dial(_ label:String,_ value:Binding<Double>,_ range:ClosedRange<Double>)->some View {
        FieldLine(name:label,width:130){
            Slider(value:value,in:range,step:range.upperBound>50 ? 10:1)
            Text(range.upperBound == 1000 ? "\(Int(value.wrappedValue/10))%":"\(Int(value.wrappedValue))")
                .font(.system(size:12)).monospacedDigit().frame(width:45,alignment:.trailing)
        }
    }
    func logo(){
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.png,.jpeg,.svg]
        if panel.runModal() == .OK,let url = panel.url {
            guard url.bytes > 0,url.bytes <= 8*1024*1024,NSImage(contentsOf:url) != nil else {desk.notify("无法载入该图片。",error:true);return}
            desk.prefs.uiCustomLogo = url.path
        }
    }
}
@MainActor extension Desk {
    func refreshPicture(){
        orReport {
            let root = try layout.home.confined("PCL/Pictures")
            let list = root.children().filter{!$0.isLink && ["png","jpg","jpeg","heic"].contains($0.pathExtension.lowercased()) && $0.bytes > 0 && $0.bytes <= 32*1024*1024}
            if let url = list.randomElement(),NSImage(contentsOf:url) != nil {prefs.wallpaper = url.path}
            else {prefs.wallpaper = ""}
            prefs.lastWallpaperChange &+= 1
        }
    }
}
struct LFBackdropImage:View {
    let image:NSImage
    let fit:Int
    let size:CGSize
    var body:some View {
        switch fit {
        case 1:Image(nsImage:image).resizable(resizingMode:.tile).frame(width:size.width,height:size.height)
        case 2:Image(nsImage:image).frame(width:size.width,height:size.height)
        case 3:Image(nsImage:image).resizable().frame(width:size.width,height:size.height)
        default:
            let options:[Alignment] = [.topLeading,.leading,.bottomLeading,.top,.center,.bottom,.topTrailing,.trailing,.bottomTrailing]
            let anchor = (4...12).contains(fit) ? options[fit-4]:.center
            Image(nsImage:image).resizable().scaledToFill().frame(width:size.width,height:size.height,alignment:anchor)
        }
    }
}

// ShellStyleThumbnail.cs, using the same 160 × 100 view box as PCLLF.
private struct ShellThumbnail:View {
    let modern:Bool
    let ink:Color
    var body:some View {
        Canvas {ctx,_ in
            let pane=ink.opacity(0.19),block=ink.opacity(0.135),soft=ink.opacity(0.78)
            func rect(_ x:CGFloat,_ y:CGFloat,_ w:CGFloat,_ h:CGFloat,_ radius:CGFloat,_ fill:Color) {
                ctx.fill(Path(roundedRect:CGRect(x:x,y:y,width:w,height:h),cornerRadius:radius),with:.color(fill))
            }
            if modern {
                rect(4,8,16,88,5,pane)
                for i in 0..<4 {rect(8,16+CGFloat(i)*11,8,6,2,i==0 ? ink:block)}
                rect(8,84,8,8,4,soft);rect(24,8,128,88,6,pane);rect(30,15,38,74,4,block)
                rect(41,30,16,16,3,soft);rect(35,52,28,4,2,soft);rect(36,62,26,9,4.5,ink)
                rect(74,15,72,18,3,block);rect(74,37,72,18,3,block);rect(74,59,34,30,3,block)
                rect(112,59,34,30,3,block);rect(126,3,31,10,5,soft)
            } else {
                rect(4,8,152,88,5,pane);rect(4,8,152,17,5,ink);rect(4,18,152,7,0,ink);rect(9,14,14,5,2,soft)
                for i in 0..<5 {rect(52+CGFloat(i)*15,14,11,5,2.5,i==0 ? pane:soft)}
                rect(9,30,42,60,4,block)
                for i in 0..<4 {rect(14,37+CGFloat(i)*10,i==0 ? 30:26,5,2,i==0 ? ink:soft)}
                rect(56,30,95,26,4,block);rect(61,36,30,4,2,soft)
                rect(56,60,95,30,4,block);rect(61,66,40,4,2,soft);rect(120,78,26,7,3.5,ink)
            }
        }.frame(width:160,height:100).accessibilityHidden(true)
    }
}
