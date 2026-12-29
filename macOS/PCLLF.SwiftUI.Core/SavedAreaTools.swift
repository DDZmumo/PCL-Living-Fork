// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct SavedArea:Decodable {
    struct Structure:Decodable {
        let name:String
        let x,z:Int
        var title:String {
            let source=name.hasPrefix("minecraft:") ? String(name.dropFirst(10)):name
            let id=source.lowercased()
            if id.hasPrefix("village") {return "村庄"}
            if id.hasPrefix("ruined_portal") {return "废弃传送门"}
            if id.hasPrefix("shipwreck") {return "沉船"}
            if id.hasPrefix("ocean_ruin") {return "海底废墟"}
            return ["desert_pyramid":"沙漠神殿","jungle_pyramid":"丛林神庙","swamp_hut":"女巫小屋",
                    "igloo":"雪屋","monument":"海底神殿","mansion":"林地府邸","pillager_outpost":"掠夺者前哨站",
                    "ancient_city":"远古城市","buried_treasure":"埋藏的宝藏","mineshaft":"废弃矿井",
                    "fortress":"下界要塞","bastion_remnant":"堡垒遗迹","end_city":"末地城","endcity":"末地城",
                    "trail_ruins":"古迹废墟","trial_chambers":"试炼密室","stronghold":"要塞"][id] ?? source
        }
    }
    struct Biome:Decodable {let name:String;let key,x,y,z,count:Int}
    let radius,dimension,x,y,z,loaded,skipped,regions:Int
    let limited:Bool
    let structures:[Structure]
    let biomes:[Biome]
    var markers:[ExplorerPoint] {
        structures.prefix(200).map{ExplorerPoint(x:$0.x,z:$0.z,name:$0.title,kind:-3,dimension:dimension)}
    }
}

struct SavedAreaTools:View {
    @ObservedObject var model:WorldExplorerModel
    @State private var radius=16
    @State private var query=""
    @State private var group=0
    var body:some View {
        VStack(alignment:.leading,spacing:9) {
            Divider()
            Text("扫描已保存区域").font(.system(size:14,weight:.semibold))
            Picker("区块半径",selection:$radius) {
                ForEach([4,8,16,24,30],id:\.self) {Text("\($0) 个区块").tag($0)}
            }
            Action(title:"扫描地图中心附近",symbol:"viewfinder"){model.inspectSavedArea(radius:radius)}
                .disabled(model.searching)
            if let result=model.survey {
                Text(NativeText.format("中心 X {0} · Y {1} · Z {2}\n{3} 个区域文件 · {4} 个有效区块",result.x,result.y,result.z,result.regions,result.loaded))
                    .font(.caption).opacity(0.85)
                if result.limited || result.skipped>0 {
                    Text(result.limited ? "已达到读取上限，显示已扫描的记录。":"已略过 \(result.skipped) 个损坏或不可读的条目。")
                        .font(.caption).foregroundStyle(.orange)
                }
                if !result.structures.isEmpty {
                    Toggle("标出存档中的结构",isOn:$model.showSurvey)
                }
                WorkbenchSegments(title:"本地结果",selection:$group,
                    entries:[(0,"结构 \(result.structures.count)"),(1,"群系 \(result.biomes.count)")])
                if result.loaded>0 {
                    TextField("筛选扫描结果",text:$query).glassInput()
                    if group==0 {
                        Text("绿色标记表示结构起始区块的中心，最多显示邻近的 200 处。")
                            .font(.caption).opacity(0.82).fixedSize(horizontal:false,vertical:true)
                        LazyVStack(alignment:.leading,spacing:4) {
                            ForEach(Array(result.structures.enumerated()),id:\.offset) {_,item in
                                if match(item.name,NativeText.localized(item.title)) {
                                    entry(.init(x:item.x,z:item.z,name:item.title,kind:-3,dimension:result.dimension),id:item.name)
                                }
                            }
                        }
                    } else {
                        Text("每 4 格采样，点击可前往离扫描中心最近的已保存样点。")
                            .font(.caption).opacity(0.82).fixedSize(horizontal:false,vertical:true)
                        LazyVStack(alignment:.leading,spacing:4) {
                            ForEach(result.biomes,id:\.name) {item in
                                let title=NativeText.localized(ExplorerInfo.title(item.name))
                                if match(item.name,title) {
                                    entry(.init(x:item.x,z:item.z,name:title,kind:-2,y:item.y,dimension:result.dimension),
                                          id:item.name+NativeText.format(" · {0} 个样点",item.count))
                                }
                            }
                        }
                    }
                }
            }
        }
    }
    private func match(_ id:String,_ label:String)->Bool {
        query.isEmpty || (id+" "+label).localizedCaseInsensitiveContains(query)
    }
    private func entry(_ point:ExplorerPoint,id:String)->some View {
        Button {
            model.go(point)
            model.notice=NativeText.localized("存档记录 · ")+id
        } label:{
            HStack {
                Text(NativeText.localized(point.name)).lineLimit(1)
                Spacer()
                Text("\(point.x), \(point.z)").font(.system(size:11.5,design:.monospaced))
            }.font(.callout).contentShape(Rectangle()).padding(.vertical,4)
        }.buttonStyle(Feedback()).help(id)
    }
}
