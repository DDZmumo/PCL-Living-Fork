// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

extension Preferences {
    func attachJava(to request:inout Parameters) {
        if let order = javaPriority,!order.isEmpty {request["javaPriority"] = order}
        if let hidden = javaHidden,!hidden.isEmpty {request["javaHidden"] = hidden.sorted()}
        if let imports = javaImports,!imports.isEmpty {request["javaImports"] = imports}
    }
}

struct JavaVendorGroup:Identifiable {
    let id:String
    let name:String
    let items:[Runtime]

    static func groups(_ runtimes:[Runtime])->[JavaVendorGroup] {
        let vendors = Dictionary(grouping:runtimes) {
            ($0.vendor ?? "").trimmingCharacters(in:.whitespacesAndNewlines).lowercased()
        }
        return vendors.map {key,items in
            let name = items.first?.vendor?.trimmingCharacters(in:.whitespacesAndNewlines) ?? ""
            return JavaVendorGroup(id:key,name:name.isEmpty ? "未知供应商":name,
                                   items:items.sorted {$0.major > $1.major})
        }.sorted {a,b in
            if a.id.isEmpty != b.id.isEmpty {return !a.id.isEmpty}
            return a.id.localizedStandardCompare(b.id) == .orderedAscending
        }
    }
}

struct JavaSettings:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var filter = ""
    @State private var downloading = false
    @State private var collapsed = Set<String>()
    @State private var editingOrder = false
    @State private var removing:Runtime?
    let importJava:()->Void

    private var busy:Bool {store.exclusiveBusy || store.scanning}
    private var java:[Runtime] {store.scan.runtimes}
    private var eligible:[Runtime] {java.filter(\.native)}
    private var filtered:[Runtime] {
        let query = filter.trimmingCharacters(in:.whitespacesAndNewlines)
        return java.filter {item in
            query.isEmpty || "Java \(item.version) \(item.archLabel) \(item.kindLabel) \(item.vendor ?? "") \(item.path)"
                .localizedCaseInsensitiveContains(query)
        }
    }
    private var count:String {
        if java.isEmpty {return ""}
        return java.count == filtered.count ? "\(java.count) 个":"\(filtered.count) / \(java.count) 个"
    }
    private var priority:Binding<String> {
        Binding(get:{store.settings.defaultJava},set:{path in
            guard !busy else {return}
            store.settings.defaultJava = path
            store.refresh()
        })
    }
    private func range(_ major:Int)->String {
        switch major {
        case 17:return "Minecraft 1.19 至 1.20.4"
        case 21:return "Minecraft 1.20.5 至 1.21.x"
        case 25:return "Minecraft 26.1 及以上"
        default:return ""
        }
    }
    private var heading:String {
        if store.scanning && java.isEmpty {return "正在搜索本机 Java"}
        return java.isEmpty ? "尚未找到 Java":"已找到 \(java.count) 个 Java"
    }
    private var hero:some View {
        HStack(spacing:16) {
            ZStack {
                Circle().fill(style.ink.opacity(0.18))
                Circle().strokeBorder(style.ink.opacity(0.35))
                CoffeeArtwork().fill(style.ink,style:FillStyle(eoFill:true)).frame(width:24,height:24)
            }.frame(width:52,height:52)
            VStack(alignment:.leading,spacing:6) {
                Text(NativeText.message(heading)).font(.system(size:20,weight:.semibold))
                if !java.isEmpty {
                    let versions = Dictionary(grouping:java,by:\.major)
                    ScrollView(.horizontal,showsIndicators:false) {
                        HStack(spacing:6) {
                            ForEach(versions.keys.sorted(by:>),id:\.self) {key in
                                chip("Java \(key) × \(versions[key]?.count ?? 0)",active:key == versions.keys.max())
                            }
                        }
                    }
                }
            }
            Spacer(minLength:0)
        }.padding(.horizontal,22).padding(.vertical,20)
            .background(LinearGradient(colors:[style.ink.opacity(0.15),.clear],startPoint:.topLeading,endPoint:.center))
            .frosted(radius:16)
    }
    private func chip(_ name:String,active:Bool = false)->some View {
        Text(NativeText.message(name)).font(.system(size:11.5)).lineLimit(1)
            .padding(.horizontal,7).padding(.vertical,3)
            .background(style.ink.opacity(active ? 0.16:0.075),in:RoundedRectangle(cornerRadius:6))
    }
    private var priorityRow:some View {
        HStack(spacing:8) {
            VStack(alignment:.leading,spacing:4) {
                Text("启动优先级").font(.system(size:15,weight:.semibold))
                Text(NativeText.localized(priority.wrappedValue.isEmpty ? "自动选用列表中首个兼容的 ARM64 Java。":"优先使用指定路径。切回自动选择可按下方顺序匹配。"))
                    .font(.system(size:12)).opacity(0.85).fixedSize(horizontal:false,vertical:true)
            }.frame(maxWidth:.infinity,alignment:.leading)
            SettingsEntryList(title:"指定 Java",selection:priority,entries:[""]+eligible.map(\.path)) {path in
                if path.isEmpty {return NativeText.localized("自动选择")}
                guard let runtime = java.first(where:{$0.path == path}) else {return NativeText.localized("指定的 Java 不可用")}
                return "Java "+runtime.version+" · "+path
            }.disabled(busy)
            IconAction(symbol:"arrow.up.arrow.down",help:"调整启动优先级",active:editingOrder) {
                withAnimation(style.spring){editingOrder.toggle()}
            }.disabled(eligible.isEmpty)
            IconAction(symbol:"arrow.clockwise",help:"搜索 Java") {store.refresh()}.disabled(busy)
        }.padding(.horizontal,20).padding(.vertical,16).frosted(radius:16)
    }
    private var priorityEditor:some View {
        SettingsGroup(title:"自动选择顺序") {
            HStack {
                Text("上方优先。游戏版本或加载器不支持的 Java 会自动跳过。")
                    .font(.callout).fixedSize(horizontal:false,vertical:true).opacity(0.84)
                Spacer()
                Action(title:"恢复默认"){store.settings.javaPriority = nil;store.refresh()}
                    .disabled(store.settings.javaPriority == nil)
            }.padding(.vertical,12)
            ForEach(Array(eligible.enumerated()),id:\.element.id) {index,entry in
                Divider()
                HStack(spacing:12) {
                    chip(String(index+1),active:index == 0)
                    VStack(alignment:.leading,spacing:4) {
                        Text("Java \(entry.version) · \(entry.vendor ?? NativeText.localized("未知供应商"))").font(.system(size:14,weight:.medium))
                        Text(entry.path).font(.caption).opacity(0.84).lineLimit(1).truncationMode(.middle)
                    }.frame(maxWidth:.infinity,alignment:.leading)
                    IconAction(symbol:"arrow.up",help:"提高优先级"){move(entry,-1)}.disabled(index == 0)
                    IconAction(symbol:"arrow.down",help:"降低优先级"){move(entry,1)}.disabled(index == eligible.count-1)
                }.padding(.vertical,10).help(entry.path)
            }
        }.disabled(busy || store.preview)
            .transition(style.motion ? .opacity.combined(with:.offset(y:-8)):.identity)
            .animation(style.spring,value:eligible.map(\.path))
    }
    private func move(_ runtime:Runtime,_ step:Int) {
        guard !busy else {return}
        store.settings.moveJava(runtime,by:step,available:eligible)
        store.refresh()
    }
    private var bodyHeader:some View {
        VStack(alignment:.leading,spacing:12) {
            HStack(spacing:8) {
                Text("本机 Java").font(.system(size:16,weight:.semibold))
                Text(NativeText.message(count)).font(.system(size:12)).opacity(0.82)
                Spacer(minLength:0)
                Action(title:"刷新") {store.refresh()}.disabled(busy)
                Action(title:"导入",run:importJava).disabled(busy)
                Action(title:"下载 Java",prominent:true) {withAnimation(style.spring){downloading = true}}
            }
            SettingsSearch(text:$filter,prompt:"筛选本机 Java 的供应商、版本、架构或路径")
            if store.scanning {Text("正在搜索本机 Java……").font(.callout)}
            else if java.isEmpty {Text("尚未找到 Java，可以刷新搜索或手动导入。").font(.callout)}
            else if filtered.isEmpty {Text("没有符合筛选条件的 Java。").font(.callout)}
            if !store.settings.defaultJava.isEmpty && !eligible.contains(where:{$0.path == store.settings.defaultJava}) {
                Text("指定的 Java 不可用。请选择有效的 ARM64 JDK，或切换为自动选择。").foregroundStyle(.orange)
            }
            if let hidden = store.settings.javaHidden,!hidden.isEmpty {
                HStack {
                    Text("已从本机列表移除 \(hidden.count) 项。").font(.callout).opacity(0.85)
                    Spacer()
                    Action(title:"恢复显示") {store.settings.javaHidden = nil;store.refresh()}
                        .disabled(store.locked || store.scanning)
                }
            }
        }.padding(20).frosted(radius:16)
    }

    private func row(_ item:Runtime)->some View {
        let path = URL(fileURLWithPath:item.path)
        let bin = path.deletingLastPathComponent()
        let managed = item.managed(in:store.storage.runtime)
        let selected = priority.wrappedValue == item.path
        return HStack(spacing:16) {
            CoffeeArtwork().fill(style.ink,style:FillStyle(eoFill:true)).frame(width:32,height:32).padding(4)
            VStack(alignment:.leading,spacing:5) {
                HStack(spacing:9) {
                    Text("Java").font(.system(size:14.5,weight:.semibold))
                    Text(item.version).font(.system(size:13)).lineLimit(1)
                    if !range(item.major).isEmpty {
                        Text(NativeText.localized(range(item.major))).font(.caption).opacity(0.78).lineLimit(1)
                    }
                }
                HStack(spacing:6) {
                    chip(item.kindLabel)
                    chip(item.archLabel)
                    if !item.native {chip("仅管理")}
                    if managed {chip("启动器安装",active:true)}
                }
                Text(bin.path).font(.system(size:12)).opacity(0.85).lineLimit(1).truncationMode(.middle)
                    .help(bin.path).textSelection(.enabled)
            }.frame(maxWidth:.infinity,alignment:.leading)
            HStack(spacing:5) {
                IconAction(symbol:selected ? "checkmark.circle.fill":"circle",help:selected ? "恢复自动选择":"设为默认",active:selected) {
                    priority.wrappedValue = selected ? "":item.path
                }.disabled(busy || !item.native)
                IconAction(symbol:"folder",help:"打开 Java 所在文件夹") {NSWorkspace.shared.open(bin)}
                IconAction(symbol:"trash",help:managed ? "移除或卸载 Java":"从列表中移除") {
                    removing = item
                }.disabled(store.locked || store.scanning || store.preview)
            }
        }.padding(.vertical,10)
    }
    private func group(_ vendor:JavaVendorGroup)->some View {
        let open = !collapsed.contains(vendor.id)
        let selected = vendor.items.first {$0.path == priority.wrappedValue}
        func expand(_ value:Bool) {
            withAnimation(style.spring) {
                if value {collapsed.remove(vendor.id)} else {collapsed.insert(vendor.id)}
            }
        }
        return VStack(alignment:.leading,spacing:0) {
            Button {expand(!open)} label:{
                HStack(spacing:10) {
                    Image(systemName:"chevron.right").rotationEffect(.degrees(open ? 90:0))
                    Text(vendor.id.isEmpty ? NativeText.localized(vendor.name):vendor.name).font(.system(size:15,weight:.semibold)).lineLimit(1)
                    Text("\(vendor.items.count) 个").font(.system(size:12)).opacity(0.82)
                    Spacer(minLength:0)
                    if let selected {chip("默认 · Java \(selected.major)",active:true)}
                }.frame(minHeight:28).contentShape(Rectangle())
            }.buttonStyle(Feedback())
                .accessibilityLabel(vendor.name).accessibilityValue(open ? "已展开":"已折叠")
                .onMoveCommand {direction in
                    if direction == .left {expand(false)}
                    if direction == .right {expand(true)}
                }
            if open {
                ForEach(Array(vendor.items.enumerated()),id:\.element.id) {index,item in
                    VStack(spacing:0) {
                        if index > 0 {Divider().padding(.leading,56)}
                        row(item)
                    }.transition(style.motion ? .opacity.combined(with:.offset(y:-6))
                        .animation(.easeOut(duration:0.16).delay(Double(min(index,5))*0.025)):.identity)
                }
            }
        }.padding(.vertical,16).padding(.horizontal,20).frosted(radius:16)
    }
    var body:some View {
        if downloading {JavaDownloads {withAnimation(style.spring){downloading = false}}}
        else {
            hero
            priorityRow
            if editingOrder {priorityEditor}
            bodyHeader
                .alert("移除 Java \(removing?.version ?? "")？",
                       isPresented:Binding(get:{removing != nil},set:{if !$0 {removing = nil}}),presenting:removing) {item in
                    Button("取消",role:.cancel){}
                    Button("从列表中移除"){store.removeJava(item,uninstall:false)}
                    if item.managed(in:store.storage.runtime) {
                        Button("卸载到废纸篓",role:.destructive){store.removeJava(item,uninstall:true)}
                    }
                } message:{item in
                    Text(item.path+NativeText.localized("\n仅移除会保留磁盘上的文件。指向它的全局设置将改用自动选择，实例设置将改为跟随全局。") +
                        (item.managed(in:store.storage.runtime) ? NativeText.localized("\n卸载会将工作台安装的整套运行环境移到废纸篓。"):""))
                }
            ForEach(JavaVendorGroup.groups(filtered)) {vendor in group(vendor)}
        }
    }
}

// Coffee glyph from GlassJavaGraphics.Icon, using its native coordinates.
private struct CoffeeArtwork:Shape {
    func path(in rect:CGRect)->Path {
        var p = Path()
        func at(_ x:CGFloat,_ y:CGFloat)->CGPoint {CGPoint(x:x,y:y)}
        p.move(to:at(3,7))
        p.addLine(to:at(17,7));p.addLine(to:at(17,9));p.addLine(to:at(21,9))
        p.addQuadCurve(to:at(23,12),control:at(23,9));p.addLine(to:at(23,13))
        p.addQuadCurve(to:at(20,16),control:at(23,16));p.addLine(to:at(16,16))
        p.addQuadCurve(to:at(9,20),control:at(14,20));p.addLine(to:at(8,20))
        p.addQuadCurve(to:at(3,15),control:at(3,20));p.closeSubpath()
        p.move(to:at(17,11));p.addLine(to:at(17,14));p.addLine(to:at(20,14))
        p.addQuadCurve(to:at(21,13),control:at(21,14));p.addLine(to:at(21,12))
        p.addQuadCurve(to:at(20,11),control:at(21,11));p.closeSubpath()
        p.addRect(CGRect(x:1,y:22,width:18,height:2))
        p.addRect(CGRect(x:7,y:1,width:2,height:4))
        p.addRect(CGRect(x:12,y:0,width:2,height:5))
        return p.applying(.init(scaleX:rect.width/24,y:rect.height/24))
    }
}
