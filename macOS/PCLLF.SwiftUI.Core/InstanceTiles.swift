// SPDX-License-Identifier: MPL-2.0
import SwiftUI

private enum LibraryCategory:String, CaseIterable {
    case star = "收藏夹", mod = "可安装 Mod", regular = "常规版本", rare = "不常用版本", special = "愚人节版本", error = "错误的版本", hidden = "隐藏的版本"
    func title(for items:[Instance]) -> String {
        guard self == .mod else {return rawValue}
        let names = Set(items.map(\.loaderName))
        guard names.count == 1,let loader = names.first,loader != "原版",!loader.isEmpty else {return rawValue}
        return NativeText.format("{0} 版本",loader)
    }
    @MainActor static func category(_ item:Instance,store:WorkbenchStore) -> Self {
        let forced = store.settings.overrides[store.key(item.id)]?.category.flatMap(Self.init(rawValue:))
        if forced == .hidden {return .hidden}
        if store.isFavorite(item) {return .star}
        if let forced {return forced}
        if !item.ready && !item.needsJava {return .error}
        return item.loaderName == "原版" ? .regular:.mod
    }
}

extension Instance {
    var loaderName:String {loader.components(separatedBy:" ").first ?? ""}
    var loaderDot:Color? {
        switch loaderName {
        case "Fabric":return Color(red:190/255,green:153/255,blue:95/255)
        case "Forge":return Color(red:105/255,green:142/255,blue:211/255)
        case "NeoForge":return Color(red:235/255,green:128/255,blue:71/255)
        case "原版":return Color(red:80/255,green:166/255,blue:119/255)
        default:return nil
        }
    }
}

struct InstanceChip:View {
    @Environment(\.workbench) private var style
    let title:String
    var dot:Color?
    var selected = false
    var warning = false
    var body:some View {
        HStack(spacing:5) {
            if let dot {Circle().fill(dot).frame(width:7,height:7)}
            Text(NativeText.localized(title)).font(.system(size:12,weight:.medium)).lineLimit(1)
        }.foregroundStyle(warning ? Color.orange:selected ? style.paper:style.ink)
            .padding(.horizontal,8).frame(minHeight:22)
            .background(warning ? Color.orange.opacity(0.16):selected ? style.ink:style.selection,in:RoundedRectangle(cornerRadius:6))
    }
}

struct LibraryContent:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var query = ""
    @State private var compact = false
    @State private var hidden = false
    @State private var pending:InstanceLocation?
    private var categories:[LibraryCategory:[Instance]] {
        let words = query.split(whereSeparator:\.isWhitespace).map(String.init)
        let matches = store.scan.instances.filter {item in
            words.allSatisfy {word in
                [item.title,item.version,item.loader,item.subtitle,item.cloneOf ?? "",store.settings.overrides[store.key(item.id)]?.note ?? ""]
                    .contains {$0.localizedCaseInsensitiveContains(word)}
            }
        }
        return Dictionary(grouping:matches,by:{LibraryCategory.category($0,store:store)})
    }
    private var hasHidden:Bool {
        store.scan.instances.contains {LibraryCategory.category($0,store:store) == .hidden}
    }
    var body:some View {
        let groups = categories
        let visible = LibraryCategory.allCases.filter { ($0 == .hidden) == hidden && groups[$0] != nil }
        VStack(spacing:0) {
            if store.scanning || store.rootError != nil {
                VStack(spacing:12) {
                    if store.scanning {ProgressView().controlSize(.large)}
                    else {LauncherGlyph(symbol:"exclamationmark.triangle",size:36)}
                    Text(NativeText.message(store.scanning ? "正在读取本地游戏实例":store.rootError ?? "加载实例列表失败"))
                        .font(.system(size:14,weight:.medium)).multilineTextAlignment(.center)
                    if !store.scanning {Action(title:"重试"){store.refresh()}}
                }.padding(.horizontal,28).padding(.vertical,20).frosted(radius:18)
                    .frame(maxWidth:.infinity,maxHeight:.infinity)
            } else if store.scan.instances.isEmpty {
                VStack(spacing:8) {
                    Text("无可用版本").font(.system(size:18,weight:.semibold))
                    Text("未找到任何版本的游戏，请先下载任意版本的游戏。\n若有已存在的游戏，请在左边的列表中选择添加已有文件夹，选择 .minecraft 文件夹将其导入。")
                        .font(.system(size:14)).opacity(0.8).multilineTextAlignment(.center)
                        .frame(maxWidth:480).fixedSize(horizontal:false,vertical:true)
                    Action(title:"下载游戏",prominent:true) {store.nav.visit(.download(.game))}.padding(.top,4)
                }.frame(maxWidth:.infinity).padding(20).frosted()
                Spacer()
            } else {
                toolbar
                if visible.isEmpty {
                    Text("没有匹配的实例").font(.system(size:14)).opacity(0.8)
                        .padding(20).frosted().frame(maxWidth:.infinity,maxHeight:.infinity)
                } else {
                    WorkbenchScroll {
                        LazyVStack(spacing:12) {
                            ForEach(visible,id:\.self) {group in
                                if let items = groups[group] {
                                    InstanceGroup(title:group.title(for:items),items:items,compact:compact,
                                        searching:!query.isEmpty,defaultOpen:visible.count == 1 || ![.error,.rare,.special].contains(group),
                                        pending:$pending)
                                }
                            }
                        }.padding(.top,12).padding(.bottom,24)
                    }
                }
            }
        }
        .padding(.leading,24).padding(.trailing,32).padding(.top,10)
        .confirmInstanceRemoval($pending)
        .onChange(of:store.settings.directoryKey(store.root)) {_ in query = ""; hidden = false}
        .onChange(of:hasHidden) {if !$0 {hidden = false}}
    }

    private var toolbar:some View {
        HStack(spacing:10) {
            HStack(spacing:9) {
                LauncherGlyph(symbol:"magnifyingglass",size:17).opacity(0.75)
                TextField("搜索实例、版本或加载器",text:$query).textFieldStyle(.plain)
                    .font(.system(size:14)).onExitCommand {query = ""}
                if !query.isEmpty {
                    IconAction(symbol:"xmark",help:"清空搜索",size:24){query = ""}
                }
            }.padding(.horizontal,12).frame(height:38).frosted(radius:8)
            HStack(spacing:0) {
                if hasHidden {
                    IconAction(symbol:hidden ? "eye":"eye.slash",help:hidden ? "显示普通版本":"查看隐藏的版本",active:hidden,size:30){
                        hidden.toggle()
                    }.keyboardShortcut(KeyEquivalent("\u{F70E}"),modifiers:[])
                }
                modeButton(false)
                modeButton(true)
            }.padding(3).frosted(radius:8)
        }
    }

    private func modeButton(_ list:Bool) -> some View {
        let title = list ? "列表视图":"卡片视图"
        return Button {compact = list} label:{
            Image(systemName:list ? "list.bullet":"square.grid.2x2.fill")
                .font(.system(size:15,weight:.semibold)).frame(width:35,height:30)
                .background(compact == list ? style.selection:Color.clear,in:RoundedRectangle(cornerRadius:6))
        }.buttonStyle(Feedback()).accessibilityLabel(NativeText.localized(title)).help(NativeText.localized(title))
            .accessibilityAddTraits(compact == list ? .isSelected:[])
    }
}

private struct InstanceGroup:View {
    @Environment(\.workbench) private var style
    @State private var open:Bool?
    let title:String
    let items:[Instance]
    let compact:Bool
    let searching:Bool
    let defaultOpen:Bool
    @Binding var pending:InstanceLocation?
    var body:some View {
        let expanded = open ?? (searching || defaultOpen)
        VStack(spacing:4) {
            Button {withAnimation(style.spring){open = !expanded}} label:{
                HStack(spacing:10) {
                    Text(NativeText.localized(title)).font(.system(size:15,weight:.semibold)).lineLimit(1)
                    Spacer()
                    InstanceChip(title:String(items.count))
                    Image(systemName:"chevron.down").rotationEffect(.degrees(expanded ? 180:0))
                        .font(.system(size:12,weight:.medium))
                }.frame(height:34).contentShape(Rectangle())
            }.buttonStyle(Feedback()).accessibilityValue(expanded ? "已展开":"已折叠")
            if expanded {
                GridContents(items:items,compact:compact,searching:searching,pending:$pending)
                    .id(compact).transition(style.motion ? .opacity.combined(with:.offset(y:-6)):.identity)
            }
        }.padding(.horizontal,14).padding(.vertical,9).frosted()
            .onChange(of:searching) { _ in open = nil }
    }
}

private struct InstanceFamily:Identifiable {
    let source:Instance
    var copies:[Instance] = []
    var id:String {source.id}

    // Group within the visible category. Hidden, starred or filtered parents
    // cannot make otherwise visible instances disappear.
    static func gather(_ items:[Instance]) -> [Self] {
        let lookup = Dictionary(items.map {($0.id,$0)},uniquingKeysWith:{first,_ in first})
        var children:[String:[Instance]] = [:]
        var heads:[Instance] = []
        for item in items {
            var head = item
            var seen:Set<String> = [item.id]
            while let id = head.cloneOf,let parent = lookup[id] {
                guard seen.insert(id).inserted,seen.count <= 33 else {head = item;break}
                head = parent
            }
            if head == item {heads.append(item)}
            else {children[head.id,default:[]].append(item)}
        }
        return heads.map {Self(source:$0,copies:children[$0.id] ?? [])}
    }
}

private struct GridContents:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let items:[Instance]
    let compact:Bool
    let searching:Bool
    @Binding var pending:InstanceLocation?
    @State private var width:CGFloat = 0
    @State private var toggles:[String:Bool] = [:]

    var body:some View {
        // GlassInstanceSelectionPage.InstanceGrid: 278 minimum plus the ten-point gutter.
        let families = InstanceFamily.gather(items)
        let columns = compact ? 1:max(1,min(4,families.count,Int((width+10)/288)))
        let tracks = Array(repeating:GridItem(.flexible(minimum:0),spacing:10,alignment:.top),count:columns)
        LazyVGrid(columns:tracks,spacing:compact ? 4:10) {
            ForEach(Array(families.enumerated()),id:\.element.id) {index,family in
                let active = family.copies.contains(where:{$0.id == store.current?.id})
                let expanded = toggles[family.id] ?? (active || searching)
                VStack(spacing:4) {
                    InstanceTile(item:family.source,index:index,compact:compact,inline:compact && width >= 560,
                                 stagger:!searching,pending:$pending,copies:family.copies.count,expanded:expanded) {
                        withAnimation(style.spring){toggles[family.id] = !expanded}
                    }
                    if expanded {
                        ForEach(family.copies) {copy in
                            HStack(spacing:6) {
                                Image(systemName:"arrow.turn.down.right").font(.system(size:12)).opacity(0.7)
                                InstanceTile(item:copy,index:0,compact:true,inline:width >= 600 && columns == 1,
                                             stagger:false,pending:$pending)
                            }
                        }
                    }
                }
            }
        }.background(GeometryReader {proxy in
            Color.clear.onAppear {width = proxy.size.width}
                .onChange(of:proxy.size.width){width = $0}
        })
    }
}

private struct InstanceTile:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var hover = false
    @State private var visible = false
    let item:Instance
    let index:Int
    let compact:Bool
    let inline:Bool
    let stagger:Bool
    @Binding var pending:InstanceLocation?
    var copies:Int = 0
    var expanded = false
    var toggleCopies:(()->Void)?
    private var selected:Bool {store.current?.id == item.id}
    private var title:String {
        guard compact,let source = item.cloneOf,item.id.hasPrefix(source + " - 测试") else {return item.id}
        return String(item.id.dropFirst(source.count + 3))
    }
    private var broken:Bool {!item.ready && !item.needsJava}
    private var note:String {
        if !item.ready {return item.reason}
        return store.settings.overrides[store.key(item.id)]?.note ?? ""
    }
    private var description:some View {
        HStack(spacing:12) {
            InstanceIcon(item:item,size:compact ? 34:42)
                .clipShape(RoundedRectangle(cornerRadius:8))
            VStack(alignment:.leading,spacing:3) {
                Text(title).font(.system(size:compact ? 14:16,weight:.semibold)).lineLimit(1)
                if !note.isEmpty {Text(note).font(.system(size:12)).lineLimit(1).opacity(0.8)}
            }.frame(maxWidth:.infinity,alignment:.leading)
            if broken || selected {
                InstanceChip(title:broken ? "需要修复":"已选择",selected:selected,warning:broken).fixedSize()
            }
            if !compact && copies > 0 {Color.clear.frame(width:52,height:20)}
        }
    }
    private var chips:some View {
        HStack(spacing:6) {
            if !item.version.isEmpty {InstanceChip(title:item.version)}
            if !item.loaderName.isEmpty {InstanceChip(title:item.loaderName,dot:item.loaderDot).fixedSize()}
        }
    }
    @ViewBuilder private var copyToggle:some View {
        if copies > 0,let toggleCopies {
            Button(action:toggleCopies) {
                HStack(spacing:3) {
                    LauncherGlyph(symbol:"doc.on.doc",size:13)
                    Text(String(copies)).font(.system(size:12,weight:.medium))
                    Image(systemName:expanded ? "chevron.up":"chevron.down").font(.system(size:9))
                }.padding(.horizontal,5).frame(height:22).background(style.selection,in:RoundedRectangle(cornerRadius:6))
            }.buttonStyle(Feedback()).help(expanded ? "收起测试副本":"展开测试副本")
        }
    }
    private var commands:some View {
        HStack(spacing:0) {
            if compact {copyToggle}
            let starred = store.isFavorite(item)
            IconAction(symbol:starred ? "heart.fill":"heart",help:starred ? "取消收藏":"收藏",size:30) {
                store.toggleFavorite(item)
            }
            IconAction(symbol:"trash",help:"移到废纸篓",size:30) {
                do {pending = try InstanceLocation(item,store:store)}
                catch {store.failure = Message(text:error.localizedDescription)}
            }.disabled(store.preview)
            IconAction(symbol:broken ? "folder":"gearshape",help:broken ? "打开文件夹":"设置",size:30) {
                if broken {InstanceLocation.open(item,in:store)}
                else {store.nav.push(.instance(item.id,.overview))}
            }
        }.disabled(store.locked || store.scanning)
    }
    var body:some View {
        let animate = style.motion && stagger && index < 8
        Button {
            guard !store.locked && !store.scanning else {return}
            if broken {store.nav.push(.instance(item.id,.overview))}
            else {store.choose(item)}
        } label:{
            HStack(spacing:10) {
                VStack(alignment:.leading,spacing:compact ? 0:7) {
                    description.frame(minHeight:compact ? 34:42)
                    if !inline {
                        chips.padding(.leading,compact ? 46:0).frame(minHeight:26)
                            .padding(.trailing,compact ? 0:94)
                    }
                }
                if inline {chips.frame(maxWidth:205,alignment:.trailing)}
            }.padding(.leading,compact ? 12:14).padding(.trailing,compact ? (copies > 0 ? 162:104):10)
                .padding(.top,compact ? 5:10).padding(.bottom,compact ? 5:7)
                .frame(maxWidth:.infinity,minHeight:compact ? 56:100,alignment:.leading)
                .background(style.ink.opacity(hover ? 0.18:selected ? 0.13:0.055),in:RoundedRectangle(cornerRadius:11))
                .overlay(RoundedRectangle(cornerRadius:11).strokeBorder(selected ? style.ink:style.border,lineWidth:selected ? 1.5:0.8))
                .contentShape(Rectangle())
        }.buttonStyle(Feedback()).disabled(store.locked || store.scanning)
            .accessibilityAddTraits(selected ? .isSelected:[])
            .help([item.id,note,item.subtitle,store.folder(item.id).path].filter{!$0.isEmpty}.joined(separator:"\n"))
            .overlay(alignment:.topTrailing) {
                if !compact {copyToggle.padding(.top,20).padding(.trailing,10)}
            }
            .overlay(alignment:compact ? .trailing:.bottomTrailing) {
                commands.padding(.trailing,8).padding(.bottom,compact ? 0:9)
            }
            .contextMenu {
                Button("设置") {store.nav.push(.instance(item.id,.overview))}
                Button("打开文件夹") {InstanceLocation.open(item,in:store)}.disabled(store.preview || store.locked)
            }
            .onHover {hover = $0}.animation(style.fade,value:hover)
            .opacity(animate && !visible ? 0:1).offset(y:animate && !visible ? 9:0)
            .onAppear {
                guard !visible else {return}
                withAnimation(animate ? .easeOut(duration:0.23).delay(Double(index)*0.032):nil){visible = true}
            }
    }
}
