// PCL Living Fork 1.8.3 · classic presentation for macOS arm64
import AppKit
import SwiftUI

extension Color {
    init(_ rgb:UInt,alpha:Double = 1) {
        self.init(.sRGB,red:Double((rgb>>16)&255)/255,green:Double((rgb>>8)&255)/255,blue:Double(rgb&255)/255,opacity:alpha)
    }
    init(wpf:String,alpha:Double? = nil) {
        let raw = UInt(wpf.dropFirst(),radix:16) ?? 0
        self.init(raw,alpha:alpha ?? (wpf.count == 9 ? Double(raw>>24)/255:1))
    }
}
struct Palette {
    let light:Bool
    func tone(_ name:String,alpha:Double? = nil) -> Color {
        Color(wpf:classic.colors[light ? "light":"dark"]?[name] ?? "#000000",alpha:alpha)
    }
    var title:Color {tone("1")}
    var muted:Color {tone("Gray3")}
    var tint:Color {tone("3")}
    var border:Color {tone("Gray5")}
    var field:Color {tone("HalfWhite")}
    var selected:Color {tone("7")}
    var fill:Color {tone("White")}
    var warning:Color {tone("WarningText")}
    var success:Color {tone("SuccessText")}
    var titleBar:LinearGradient {
        LinearGradient(colors:[tone("Title0"),tone("Title1"),tone("Title2")],startPoint:.leading,endPoint:.trailing)
    }
}
extension View {
    func tile(_ pal:Palette,selected:Bool = false,radius:CGFloat = 8) -> some View {
        background(selected ? pal.selected:pal.tone("Card",alpha:0.89),in:RoundedRectangle(cornerRadius:radius))
    }
    func keyboardHelp(_ label:String) -> some View {help(label).accessibilityLabel(Text(label))}
}
struct PressStyle:ButtonStyle {
    @Environment(\.isEnabled) var enabled
    @Environment(\.accessibilityReduceMotion) var reduced
    func makeBody(configuration:Configuration) -> some View {
        configuration.label.opacity(enabled ? 1:0.54)
            .scaleEffect(configuration.isPressed && !reduced ? 0.96:1)
            .animation(reduced ? nil:.easeOut(duration:0.1),value:configuration.isPressed)
            .contentShape(Rectangle())
    }
}
struct LFButton<Label:View>:View {
    @Environment(\.colorScheme) var scheme
    var emphasize = false
    var destructive = false
    var height:CGFloat = 35
    var action:()->Void
    @ViewBuilder var label:()->Label
    @State private var hover = false
    var body:some View {
        let p = Palette(light:scheme == .light)
        let stroke = destructive ? p.tone("RedDark"):(hover ? p.tint : p.tone(emphasize ? "2":"1"))
        Button(action:action){
            label().font(.system(size:13)).foregroundStyle(stroke)
                .frame(maxWidth:.infinity).frame(height:height)
                .background(hover ? p.selected:p.field,in:RoundedRectangle(cornerRadius:6))
                .overlay(RoundedRectangle(cornerRadius:6).strokeBorder(stroke,lineWidth:1))
                .contentShape(Rectangle())
        }.buttonStyle(PressStyle()).onHover{hover = $0}
    }
}
struct ActionButton:View {
    let name:String
    var icon:String
    let primary:Bool
    let action:()->Void
    init(_ name:String,_ icon:String = "",primary:Bool = false,action:@escaping ()->Void) {
        self.name = name;self.icon = icon;self.primary = primary;self.action = action
    }
    var body:some View {
        LFButton(emphasize:primary,height:32,action:action) {
            Text(name).lineLimit(1).padding(.horizontal,15)
        }.fixedSize(horizontal:true,vertical:false)
    }
}
struct LFIconButton:View {
    @Environment(\.colorScheme) var scheme
    let data:String
    let label:String
    var width:CGFloat = 28
    var glyph:CGFloat = 15
    var title = false
    var action:()->Void
    @State private var hover = false
    var body:some View {
        let p = Palette(light:scheme == .light)
        Button(action:action) {
            LFIcon(data,glyph).foregroundStyle(title ? p.tone("TitleForeground") : p.tone(hover ? "3":"1"))
                .frame(width:width,height:width).background(hover ? (title ? .white.opacity(0.20):p.tone("6")):Color.clear,in:Circle())
                .contentShape(Rectangle())
        }.buttonStyle(PressStyle()).keyboardHelp(label).onHover{hover = $0}
    }
}
struct GlyphButton:View {
    var icon:String
    var hint:String
    var size:CGFloat = 28
    var active:Bool = false
    var action:()->Void
    @State private var hover = false
    @Environment(\.colorScheme) var scheme
    init(_ icon:String,_ hint:String,size:CGFloat = 28,active:Bool = false,action:@escaping ()->Void) {
        self.icon = icon;self.hint = hint;self.size = size;self.active = active;self.action = action
    }
    var body:some View {
        let p = Palette(light:scheme == .light)
        let iconMap = ["arrow.clockwise":"IconButtonRefresh","heart":"IconButtonLikeLine","heart.fill":"IconButtonLikeFill","folder":"IconButtonOpen","trash":"IconButtonDelete","pencil":"IconButtonEdit","xmark":"IconButtonCross","plus":"PlusLogo","info.circle":"IconButtonInfo","gearshape":"IconButtonSetup","checkmark":"IconButtonCheck","arrow.up":"IconButtonArrowUp","arrow.down":"IconButtonArrowDown"]
        Button(action:action) {
            Group {
                if let data = iconMap[icon] { LFIcon(data,size*0.51) }
                else {Image(systemName:icon).font(.system(size:size*0.48))}
            }.frame(width:size,height:size)
                .foregroundStyle(hover || active ? p.tint:p.title)
                .background(hover || active ? p.selected : Color.clear,in:RoundedRectangle(cornerRadius:6))
                .contentShape(Rectangle())
        }.buttonStyle(PressStyle()).keyboardHelp(hint).onHover{hover = $0}
    }
}
struct LFTab:View {
    @Environment(\.colorScheme) var scheme
    let element:XamlElement
    let selected:Bool
    var login = false
    let action:()->Void
    @State private var hover = false
    var body:some View {
        let p = Palette(light:scheme == .light)
        let glyphSize = element.units("LogoScale",1)*16
        let fg = login ? p.tone(selected ? "OnAccent":"3") : p.tone(selected ? "3":"TitleForeground")
        let fill = selected ? p.tone(login ? "3":"TitleSelected") : (hover ? (login ? p.tone("7") : .white.opacity(0.17)):.clear)
        Button(action:action){
            HStack(spacing:8) {
                if !element.logo.isEmpty { LFIcon(element.logo,glyphSize).frame(width:16,height:16) }
                Text(element.caption).font(.system(size:13)).lineLimit(1)
            }.padding(.horizontal,login ? 12:14).frame(height:27)
                .foregroundStyle(fg).background(fill,in:Capsule())
                .contentShape(Rectangle())
        }.buttonStyle(PressStyle()).onHover{hover = $0}
            .accessibilityAddTraits(selected ? .isSelected:[])
    }
}
struct LFCheck:View {
    @Environment(\.colorScheme) var scheme
    let title:String
    @Binding var on:Bool
    var body:some View {
        let p = Palette(light:scheme == .light)
        Button{on.toggle()} label:{
            HStack(spacing:7) {
                RoundedRectangle(cornerRadius:4).fill(on ? p.tint:p.field)
                    .overlay(RoundedRectangle(cornerRadius:4).strokeBorder(on ? p.tint:p.title,lineWidth:1))
                    .overlay{if on {LFIcon("IconButtonCheck",10).foregroundStyle(p.tone("OnAccent"))}}
                    .frame(width:15,height:15)
                Text(title).font(.system(size:13)).lineLimit(2).foregroundStyle(p.title)
            }.frame(minHeight:22)
        }.buttonStyle(PressStyle()).accessibilityValue(on ? "已勾选":"未勾选")
    }
}
struct LFCard<Content:View>:View {
    @Environment(\.workbench) private var workbench
    @Environment(\.colorScheme) var scheme
    var title:String
    var padding:CGFloat
    var bodyContent:Content
    init(_ title:String = "",padding:CGFloat = 15,@ViewBuilder content:()->Content){
        self.title=title;self.padding=padding;bodyContent = content()
    }
    var body:some View {
        let p = Palette(light:scheme == .light)
        if workbench {
            let glass=GlassColors(light:scheme == .light)
            VStack(alignment:.leading,spacing:9) {
                if !title.isEmpty {
                    Text(title).font(.system(size:15,weight:.semibold)).foregroundStyle(glass.ink)
                        .padding(.horizontal,10).padding(.vertical,3)
                        .background(glass.card.opacity(0.42),in:RoundedRectangle(cornerRadius:8))
                }
                bodyContent.frame(maxWidth:.infinity,alignment:.leading).padding(padding)
                    .modifier(GlassShape(fill:glass.card.opacity(scheme == .light ? 0.52:0.69),radius:14))
                    .glassRegion()
            }
        } else {
        VStack(alignment:.leading,spacing:0) {
            if !title.isEmpty { Text(title).font(.system(size:13,weight:.semibold)).foregroundStyle(p.title).padding(.horizontal,15).frame(height:36) }
            bodyContent.frame(maxWidth:.infinity,alignment:.leading).padding(.horizontal,padding).padding(.top,title.isEmpty ? padding:1).padding(.bottom,padding)
        }.background(p.tone("Card",alpha:0.9),in:RoundedRectangle(cornerRadius:8))
        .shadow(color:p.tone("Shadow",alpha:0.13),radius:5)
        }
    }
}
struct LFListRow:View {
    @Environment(\.colorScheme) var scheme
    var label:String
    var icon:String = ""
    var detail:String = ""
    var selected:Bool = false
    var height:CGFloat = 36
    var action:()->Void
    @State private var hover = false
    var body:some View {
        let p = Palette(light:scheme == .light)
        Button(action:action) {
            HStack(spacing:10) {
                Rectangle().fill(selected ? p.tint:Color.clear).frame(width:2,height:height*0.65)
                if !icon.isEmpty {LFIcon(icon,16).frame(width:18)}
                VStack(alignment:.leading,spacing:3) {
                    Text(label).font(.system(size:13)).lineLimit(1)
                    if !detail.isEmpty {
                        Text(detail).font(.system(size:12)).foregroundStyle(p.muted).lineLimit(1).truncationMode(.middle)
                    }
                }
                Spacer(minLength:4)
            }.padding(.trailing,12).frame(height:height)
                .foregroundStyle(selected || hover ? p.tint:p.title)
                .background((hover || selected) ? p.selected.opacity(hover ? 0.85:0.68):Color.clear)
                .contentShape(Rectangle())
        }.buttonStyle(PressStyle()).onHover{hover = $0}
    }
}
struct Segment<T:Hashable>:View {
    let choices:[T]
    @Binding var selected:T
    var title:(T)->String
    var body:some View {
        HStack(spacing:4) {
            ForEach(choices,id:\.self) { option in
                LFTab(element:["Text":title(option)],selected:selected == option,login:true){selected = option}
            }
        }.fixedSize()
    }
}
struct SearchBox:View {
    @Environment(\.colorScheme) var scheme
    let prompt:String
    @Binding var text:String
    var onSearch:(()->Void)?
    var body:some View {
        let p = Palette(light:scheme == .light)
        HStack(spacing:5) {
            TextField(prompt,text:$text).textFieldStyle(.plain).onSubmit{onSearch?()}
            if !text.isEmpty {GlyphButton("xmark","清空",size:20){text = ""}}
        }.padding(.horizontal,8).frame(height:30)
            .background(p.field,in:RoundedRectangle(cornerRadius:6))
            .overlay(RoundedRectangle(cornerRadius:6).strokeBorder(p.border))
    }
}
struct LFSide:View {
    @Environment(\.workbench) private var workbench
    let markup:String
    @Binding var selected:String
    var hidden:Set<String> = []
    var extra:[XamlElement] = []
    var onChange:((String)->Void)? = nil
    private var rows:[XamlElement] {
        let nodes = classic.pages[markup] ?? []
        return nodes.filter { item in
            let text = item.caption
            return (item["Kind"] == "MyListItem" || item["Kind"] == "TextBlock" && !text.isEmpty && text.count < 14)
                && !hidden.contains(item.controlName) && item["Visibility"] != "Collapsed"
        } + extra
    }
    var body:some View {
        ScrollView {
            LazyVStack(alignment:.leading,spacing:0) {
                ForEach(Array(rows.enumerated()),id:\.offset){_,el in
                    if el["Kind"] == "TextBlock" {
                        Text(el.caption).font(.system(size:12)).opacity(0.6).padding(.leading,13).padding(.top,18).padding(.bottom,5)
                    } else {
                        if workbench {
                            GlassTool(el.caption,selected:el.controlName==selected,size:nil,height:34,action:{
                                selected=el.controlName;onChange?(el.controlName)
                            }) {
                                HStack(spacing:9){
                                    LFIcon(el.logo,16).frame(width:17)
                                    Text(el.caption).font(.system(size:14)).lineLimit(1)
                                    Spacer(minLength:0)
                                }.padding(.horizontal,11)
                            }
                        } else {
                        LFListRow(label:el.caption,icon:el.logo,selected:el.controlName == selected,height:el.units("Height",36)) {
                            selected = el.controlName; onChange?(el.controlName)
                        }
                        }
                    }
                }
            }.padding(.vertical,12)
        }
    }
}
struct LFScroll<Content:View>:View {
    @Environment(\.workbench) private var workbench
    let content:Content
    init(@ViewBuilder content:()->Content){self.content=content()}
    var body:some View {
        ScrollView {
            VStack(alignment:.leading,spacing:workbench ? 22:15) {content}
                .frame(maxWidth:.infinity,alignment:.leading).padding(.horizontal,workbench ? 24:25)
                .padding(.top,workbench ? 16:25).padding(.bottom,25)
        }
    }
}

struct SmallArtwork:View {
    @Environment(\.colorScheme) var scheme
    let data:Data?
    let symbol:String
    let size:CGFloat
    var body:some View {
        let p = Palette(light:scheme == .light)
        Group {
            if let data = data,let icon = NSImage(data:data),icon.size.width <= 4096,icon.size.height <= 4096 {
                Image(nsImage:icon).resizable().interpolation(.none).scaledToFit()
            } else {
                Image(systemName:symbol).font(.system(size:size*0.45)).foregroundStyle(p.tint)
                    .frame(width:size,height:size).background(p.selected,in:RoundedRectangle(cornerRadius:9))
            }
        }.frame(width:size,height:size).clipShape(RoundedRectangle(cornerRadius:9)).accessibilityHidden(true)
    }
}

struct RemoteArtwork:View {
    let item:ProjectHit
    @State var image:Data?
    var body:some View {
        SmallArtwork(data:image,symbol:item.kind.icon,size:48)
            .task(id:item.id) {
                guard let url = URL(string:item.icon),OriginPolicy.valid(url,hosts:["cdn.modrinth.com","cdn-raw.modrinth.com"]) else {return}
                image = try? await HTTP.fetch(item.icon,limit:1_048_576)
            }
    }
}
