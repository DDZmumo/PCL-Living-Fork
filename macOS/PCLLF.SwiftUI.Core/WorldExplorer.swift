// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

struct SeedLauncher:View {
    @EnvironmentObject private var store:WorkbenchStore
    @State private var seed = "0"
    @State private var version = ""
    @State private var catalog:ExplorerCatalog?
    @State private var explorer:ExplorerInput?
    @State private var error:String?
    @State private var retry = 0
    private var valid:Bool {
        !seed.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty && seed.utf16.count<=256 &&
            !version.isEmpty && !store.preview
    }
    var body:some View {
        VStack(alignment:.leading,spacing:10) {
            Label("输入种子",systemImage:"globe.asia.australia").font(.system(size:15,weight:.semibold))
            HStack(spacing:8) {
                TextField("数字或文字种子",text:$seed).glassInput().onSubmit {open()}
                IconAction(symbol:"dice",help:"随机种子"){seed=String(Int64.random(in:Int64.min...Int64.max))}
                DownloadChoice(label:"生成版本",value:$version,options:catalog?.versions ?? []) {
                    "Java "+$0
                }.frame(width:138)
                Action(title:"开始探索",symbol:"map",prominent:true){open()}.disabled(!valid)
            }
            if let error {
                HStack {Text(error).foregroundStyle(.orange);Action(title:"重试"){retry += 1}}
            } else {
                Text("在本机预测群系、结构和出生点。自定义生成器、模组或不同版本可能改变实际地形。")
                    .font(.system(size:12)).opacity(0.8).fixedSize(horizontal:false,vertical:true)
            }
        }.padding(15).frosted(radius:14)
            .task(id:retry) {
                guard !store.preview else {return}
                error=nil
                do {
                    let values=try await ExplorerCatalog.read()
                    guard !Task.isCancelled else {return}
                    catalog=values
                    let current=store.current?.version ?? ""
                    version=values.versions.contains(current) ? current:values.versions.first ?? ""
                } catch where Task.isCancelled {}
                catch {self.error=error.localizedDescription}
            }
            .sheet(item:$explorer){source in WorldExplorerSheet(source:source)}
    }
    private func open() {
        guard valid else {return}
        let assets:Parameters=store.current.map {item in
            InstanceRevision(root:store.root.path,volume:store.settings.gameVolume ?? "",id:item.id,
                             revision:store.revision,shared:store.isShared(item.id)).input
        } ?? ["root":store.root.path,"gameVolume":store.settings.gameVolume ?? ""]
        explorer=ExplorerInput(seed:seed,version:version,storage:store.storage.directory,assets:assets)
    }
}

struct WorldExplorerSheet:View {
    @Environment(\.workbench) private var style
    @Environment(\.dismiss) private var dismiss
    @StateObject private var model:WorldExplorerModel
    @StateObject private var viewport=VoxelViewportState()
    @State private var sidebar = 0
    @State private var showPanel = true
    @State private var retry = 0
    @State private var pendingDelete:ExplorerPoint?
    @State private var note = ""
    @State private var pinY = ""
    @State private var x = ""
    @State private var z = ""
    @State private var y = ""
    @State private var address = false
    init(source:ExplorerInput) {_model=StateObject(wrappedValue:WorldExplorerModel(source))}
    #if WORKBENCH_CHECKS
    // Tests observe the real asynchronous state and wait for the actual frame.
    init(observing model:WorldExplorerModel,viewport:VoxelViewportState) {
        _model=StateObject(wrappedValue:model)
        _viewport=StateObject(wrappedValue:viewport)
    }
    #endif
    private var size:CGSize {
        let bounds=NSScreen.main?.visibleFrame.size ?? CGSize(width:1240,height:820)
        return CGSize(width:min(1144,max(812,bounds.width-110)),height:min(736,max(526,bounds.height-106)))
    }
    private var dimension:Binding<Int> {Binding(get:{model.camera.dimension},set:{value in
        withAnimation(style.fade) {model.changeDimension(value)}
    })}
    private var renderKey:MapRequest? {model.info == nil || model.mode != 0 ? nil:model.camera}
    private func origin(_ info:ExplorerInfo)->String {
        if info.saved {return NativeText.localized("本地存档")}
        if model.mode==1,viewport.exact,let scene=viewport.renderer?.scene,(scene.generated ?? 0)>0 {
            return NativeText.localized(scene.projected>0 ? "原版生成与预测":"原版生成")
        }
        let release=info.generation.flatMap{$0==info.version ? nil:" "+$0} ?? ""
        return NativeText.localized("种子预测")+release+(info.experimental ? NativeText.localized(" · 实验版本"):"")
    }
    private var header:some View {
        HStack(spacing:10) {
            IconAction(symbol:"xmark",help:"关闭地图"){dismiss()}.keyboardShortcut(.cancelAction)
            VStack(alignment:.leading,spacing:2) {
                Text(model.info?.title ?? model.source.title).font(.system(size:18,weight:.semibold)).lineLimit(1)
                if let info=model.info {
                    Text(origin(info)+(info.seed.map{" · "+$0} ?? "")).font(.system(size:11.5,design:.monospaced))
                        .lineLimit(1).opacity(0.82).textSelection(.enabled)
                }
            }.frame(maxWidth:.infinity,alignment:.leading)
            WorkbenchSegments(title:"维度",selection:dimension,entries:[(0,"主世界"),(-1,"下界"),(1,"末地")])
                .frame(width:221)
            WorkbenchSegments(title:"视图",selection:$model.mode,entries:[(0,"2D"),(1,"3D")]).frame(width:106)
            IconAction(symbol:"arrow.clockwise",help:"重新读取地图"){model.camera.refresh += 1}
            if let path=model.source.parameters["storage"] as? String {
                WorldCacheButton(storage:URL(fileURLWithPath:path))
                    .disabled(model.busy || model.searching || viewport.loading)
            }
            IconAction(symbol:"square.and.arrow.up",help:"导出地图 PNG"){export()}
                .disabled(model.mode == 0 ? model.busy || model.image == nil:viewport.loading || viewport.renderer == nil)
            IconAction(symbol:"sidebar.right",help:showPanel ? "收起工具栏":"展开工具栏",active:showPanel) {
                withAnimation(style.spring){showPanel.toggle()}
            }
        }
    }
    private var footer:some View {
        HStack(spacing:10) {
            Button {
                x=String(model.camera.x);z=String(model.camera.z);y=model.camera.y.map(String.init) ?? ""
                address=true
            } label:{
                Label("X \(model.camera.x)  Z \(model.camera.z)",systemImage:"location.viewfinder")
                    .font(.system(size:12,weight:.medium,design:.monospaced)).padding(.horizontal,10)
                    .frame(height:32).background(style.selection,in:RoundedRectangle(cornerRadius:8))
            }.buttonStyle(Feedback()).popover(isPresented:$address){coordinates}
            Text("Y "+String(model.camera.y ?? model.top)).monospacedDigit().frame(width:54)
            Slider(value:Binding(get:{Double(model.camera.y ?? model.top)},set:{model.camera.y=Int($0)}),
                in:Double(model.height.lowerBound)...Double(model.height.upperBound),step:1)
                .accessibilityLabel("Y 轴切片")
            Action(title:"地表"){model.camera.y=nil;model.selected=nil;model.probe=nil}
            if model.mode==0 && model.busy || model.mode==1 && viewport.loading {ProgressView().controlSize(.small).frame(width:26)}
        }
    }
    private var coordinates:some View {
        VStack(alignment:.leading,spacing:10) {
            Text("前往坐标").font(.headline)
            HStack {
                TextField("X",text:$x).glassInput()
                TextField("Y",text:$y).glassInput()
                TextField("Z",text:$z).glassInput()
            }
            Text("Y 留空则保留当前切片。").font(.caption)
            HStack {
                Action(title:"取消"){address=false}
                Spacer()
                Action(title:"前往",prominent:true) {
                    guard let a=Int(x),let b=Int(z),(-30_000_000...30_000_000).contains(a),(-30_000_000...30_000_000).contains(b),
                          y.isEmpty || Int(y).map(model.height.contains) == true else {
                        model.notice="坐标超出范围，请检查 X、Z 及当前维度的高度。";return
                    }
                    model.go(.init(x:a,z:b,name:"输入的坐标",kind:0,y:Int(y),dimension:model.camera.dimension))
                    address=false
                }
            }
        }.padding(14).frame(width:322)
    }

    var body:some View {
        VStack(alignment:.leading,spacing:12) {
            header
            if let info=model.info {
                HStack(spacing:12) {
                    VStack(alignment:.leading,spacing:10) {
                        if model.mode == 0 {
                            WorldMapCanvas(model:model)
                        } else {
                            WorldVoxelView(model:model,state:viewport)
                                .transition(style.motion ? .scale(scale:0.98).combined(with:.opacity):.identity)
                        }
                        footer
                        if let error=model.problem {
                            HStack {
                                Text(error).foregroundStyle(.orange).lineLimit(3)
                                Spacer()
                                Action(title:"重试"){model.camera.refresh += 1}
                            }
                        }
                    }
                    if showPanel {
                        VStack(alignment:.leading,spacing:10) {
                            WorkbenchSegments(title:"地图工具",selection:$sidebar,entries:[(0,"图层"),(1,"查找"),(2,"标记")])
                            ScrollView {
                                VStack(alignment:.leading,spacing:10) {
                                    if sidebar == 0 {layers(info)}
                                    else if sidebar == 1 {search(info)}
                                    else {marks}
                                    if let notice=model.notice {
                                        Text(notice).font(.caption).opacity(0.84).fixedSize(horizontal:false,vertical:true)
                                    }
                                }.padding(.trailing,5).frame(maxWidth:.infinity,alignment:.leading)
                            }
                            if let point=model.selected {selection(point)}
                        }.padding(12).frame(width:260).frosted(radius:14)
                            .transition(style.motion ? .move(edge:.trailing).combined(with:.opacity):.identity)
                    }
                }
            } else {
                Spacer()
                if let error=model.problem {
                    VStack(spacing:12) {
                        Text(error).foregroundStyle(.orange)
                        Action(title:"重新打开"){retry += 1}
                    }.frame(maxWidth:.infinity)
                } else {ProgressView("正在读取地图信息…").frame(maxWidth:.infinity)}
                Spacer()
            }
        }.padding(16).frame(width:size.width,height:size.height)
            .background(style.paper).foregroundStyle(style.ink)
            .environment(\.colorScheme,style.dark ? .dark:.light)
            .task(id:retry){await model.initialize()}
            .task(id:renderKey){if let key=renderKey {await model.render(key)}}
            .animation(style.fade,value:model.mode)
            .onDisappear {model.cancel()}
            .alert(item:$pendingDelete) {item in
                Alert(title:Text(NativeText.format("删除标记「{0}」？",item.name)),primaryButton:.destructive(Text("删除")){
                    model.edit(item,note:"",remove:true)
                },secondaryButton:.cancel(Text("取消")))
            }
    }

    @ViewBuilder private func layers(_ info:ExplorerInfo)->some View {
        if info.saved {
            if let raster=model.raster {
                Text("已读取 \(raster.loaded) 个区块，跳过 \(raster.skipped) 个异常区块。").font(.caption).opacity(0.85)
            }
            if info.seed != nil {
                Toggle("在未探索区域叠加预测",isOn:$model.camera.overlay)
                if model.camera.overlay {
                    HStack {
                        Text("预测层").font(.caption)
                        Slider(value:$model.camera.opacity,in:0.1...1,step:0.05)
                        Text(model.camera.opacity.formatted(.percent.precision(.fractionLength(0)))).font(.caption)
                    }
                }
            }
        }
        Toggle("缩放时自动切换 2D / 3D",isOn:$model.automatic)
        if model.mode == 1 {
            WorldVoxelControls(model:model,state:viewport)
        } else {
            Toggle("方向阴影",isOn:$model.camera.shade)
            Toggle("群系名称",isOn:$model.labels)
            Toggle("群系边界",isOn:$model.camera.borders)
            Toggle("区块网格",isOn:$model.grid)
            if model.camera.dimension==0 && info.seed != nil {Toggle("史莱姆区块",isOn:$model.camera.slime)}
            Toggle("导出时附上种子和坐标",isOn:$model.watermark)
            Divider()
        }
        if info.seed != nil && model.mode==0 {
            Text("结构预测").font(.system(size:14,weight:.semibold))
            Text("按种子推算候选位置，实际存档可能不同。")
                .font(.caption).opacity(0.8).fixedSize(horizontal:false,vertical:true)
            ForEach(model.structures) {item in
                Toggle(item.name,isOn:Binding(get:{model.camera.features.contains(item.type)},set:{enabled in
                    if enabled {model.camera.features.insert(item.type)} else {model.camera.features.remove(item.type)}
                }))
            }.disabled(info.saved && !model.camera.overlay)
        }
    }

    @ViewBuilder private func search(_ info:ExplorerInfo)->some View {
        if let player=info.player {destination(player)}
        if let spawn=info.spawn {destination(spawn)}
        if info.saved {SavedAreaTools(model:model)}
        if info.seed != nil {
            Divider()
            Text("最近结构").fontWeight(.medium)
            DownloadChoice(label:"选择结构",value:$model.structure,options:model.structures.map{String($0.id)},title:{id in
                model.structures.first(where:{String($0.id)==id})?.name ?? "选择结构"
            })
            Action(title:"按种子查找结构",symbol:"magnifyingglass"){model.search(biome:false)}.disabled(model.searching)
            Divider()
            Text("生物群系").fontWeight(.medium)
            DownloadChoice(label:"选择群系",value:$model.biome,options:info.biomes.map(\.name),title:ExplorerInfo.title)
            HStack {
                Action(title:"查找群系"){model.search(biome:true)}.disabled(model.searching || model.biome.isEmpty)
                Action(title:model.camera.focus == nil ? "高亮":"清除高亮") {
                    model.camera.focus = model.camera.focus == nil ? info.biomes.first(where:{$0.name==model.biome})?.key:nil
                }
            }
            Text("搜索基于所选切片与种子，不会运行 Minecraft 或加载模组代码。")
                .font(.caption).opacity(0.8).fixedSize(horizontal:false,vertical:true)
        } else {Text("这个存档缺少可用的种子或生成版本，仍可查看已保存的区域。").font(.callout)}
        if model.searching {HStack {ProgressView().controlSize(.small);Action(title:"停止查找"){model.cancelSearch()}}}
    }

    private var marks:some View {
        let sampled=model.raster?.sample(x:model.camera.x,z:model.camera.z)?.1
        let position=model.selected ?? ExplorerPoint(x:model.camera.x,z:model.camera.z,name:"地图中心",kind:0,y:sampled ?? model.camera.y,dimension:model.camera.dimension)
        let elevation=position.y ?? Int(pinY)
        return Group {
            Text(position.label).font(.system(size:12,design:.monospaced))
            if position.y == nil {
                TextField("标记高度 Y",text:$pinY).glassInput()
                Text("这里没有可靠的高度，请填写 Y 坐标。").font(.caption).opacity(0.82)
            }
            TextField("标记名称",text:$note).glassInput()
            Action(title:"保存到本地",symbol:"mappin",prominent:true) {
                var mark=position
                mark.y=elevation
                model.edit(mark,note:note)
                note=""
                pinY=""
            }.disabled(model.saving || elevation.map(model.height.contains) != true ||
                note.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty || note.utf16.count>128)
            Divider()
            Text("本地标记 · \(model.pins.count)").fontWeight(.medium)
            if model.pins.isEmpty {Text("点击地图选取要标记的位置。").font(.caption).opacity(0.8)}
            ForEach(model.pins) {point in
                HStack {
                    destination(point)
                    IconAction(symbol:"trash",help:"删除标记",size:26){pendingDelete=point}.disabled(model.saving)
                }
            }
        }
    }
    private func destination(_ point:ExplorerPoint)->some View {
        Button {model.go(point)} label:{
            VStack(alignment:.leading,spacing:3) {
                Text(point.name).fontWeight(.medium).lineLimit(1)
                Text(NativeText.localized(point.dimension==0 ? "主世界":point.dimension<0 ? "下界":"末地")+" · "+point.label)
                    .font(.system(size:11.5)).opacity(0.8).lineLimit(1)
            }.padding(8).frame(maxWidth:.infinity,alignment:.leading)
                .background(style.selection,in:RoundedRectangle(cornerRadius:8))
        }.buttonStyle(Feedback()).help(point.name+"\n"+point.label)
    }
    private func selection(_ point:ExplorerPoint)->some View {
        VStack(alignment:.leading,spacing:6) {
            Divider()
            HStack(spacing:5) {
                Text(point.label).font(.system(size:12,weight:.semibold,design:.monospaced)).lineLimit(1)
                Spacer(minLength:0)
                IconAction(symbol:"xmark",help:"清除选中",size:22){model.selected=nil;model.probe=nil}
            }
            if let probe=model.probe {
                if !probe.known {Text("未探索区域").font(.caption)}
                else {
                    Text(NativeText.localized(probe.saved ? "存档":probe.generated==true ? "原版生成":"种子预测")+" · "+NativeText.localized(ExplorerInfo.title(probe.biome)))
                        .font(.callout).lineLimit(2)
                    if !probe.block.isEmpty {Text(probe.block).font(.caption).textSelection(.enabled)}
                    if probe.slime == true {Text("史莱姆区块").font(.caption).foregroundStyle(.green)}
                }
            }
            HStack(spacing:6) {
                Action(title:"复制坐标"){copyText("/tp "+point.coordinates);model.notice="已复制传送命令。"}
                IconAction(symbol:"mappin",help:"添加标记",size:30){sidebar=2}
                IconAction(symbol:"scope",help:"设为中心",size:30){model.camera.center(point.x,point.z)}
            }
        }
    }
    private func export() {
        if model.mode==1 {viewport.export("Minecraft-3D");return}
        do {
            guard let image=ExplorerExport.snapshot(model) else {throw WorkbenchError("没有可导出的地图。")}
            if try ExplorerExport.png(image,filename:"Minecraft-Map") {model.notice="地图已导出。"}
        } catch {model.problem=error.localizedDescription}
    }
}
