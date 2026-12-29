// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

extension StarLayout.Role {
    var tint:Color {
        switch self {
        case .selected:return Color(red:0.56,green:0.43,blue:0.97)
        case .required:return Color(red:0.25,green:0.58,blue:0.96)
        case .dependent:return Color(red:0.12,green:0.69,blue:0.55)
        case .shared:return Color(red:0.36,green:0.70,blue:0.80)
        case .optional:return .gray
        case .problem:return Color(red:0.95,green:0.32,blue:0.35)
        case .alternative:return .orange
        }
    }
}

struct ModStarView:View {
    @Environment(\.workbench) private var style
    let network:ModNetwork
    @Binding var limit:Int
    var open:((ModNetwork.Node)->Void)?
    var local = false
    @State private var selected:String?
    @State private var optional = true
    @State private var reset = 0
    @State private var scale:CGFloat = 1
    @State private var showingLines = false

    private func choose(_ id:String) {
        withAnimation(style.spring) {
            selected = id
            scale = 1
            reset += 1
        }
    }
    private func toolbar(_ scene:StarLayout)->some View {
        let names = Dictionary(network.nodes.map{($0.id,$0.name)},uniquingKeysWith:{a,_ in a})
        return HStack(spacing:8) {
            DownloadChoice(label:"查找模组",value:Binding(get:{scene.center.id},set:choose),
                options:network.nodes.map(\.id),title:{names[$0] ?? $0},icon:"magnifyingglass")
                .frame(maxWidth:225)
            Action(title:"回到当前模组"){choose(network.origin)}
            Spacer(minLength:0)
            if network.links.contains(where:{$0.kind=="optional"}) {
                Toggle("可选关联",isOn:$optional).toggleStyle(.checkbox).font(.system(size:12))
            }
            Text("节点上限").font(.system(size:12.5))
            Picker("节点上限",selection:$limit) {
                ForEach([15,30,50,100],id:\.self){Text(String($0)).tag($0)}
            }.labelsHidden().frame(width:76)
            Text("\(scene.nodes.count)/\(scene.total)").font(.system(size:12)).monospacedDigit().opacity(0.82)
        }
    }
    private func legend(_ scene:StarLayout)->some View {
        let palette:[StarLayout.Role] = [.selected,.required,.dependent,.shared,.optional,.problem,.alternative]
        let visible = Set(scene.roles.values)
        return HStack(spacing:12) {
            ForEach(palette.filter{visible.contains($0)},id:\.self) {role in
                HStack(spacing:5) {Circle().fill(role.tint).frame(width:8,height:8);Text(NativeText.localized(role.rawValue))}
            }
            Spacer()
            if scene.links.contains(where:\.uncertain) {Text("虚线表示关系待确认").opacity(0.78)}
            Text("箭头指向前置").opacity(0.78)
        }.font(.system(size:12))
    }
    private func footer(_ scene:StarLayout)->some View {
        let focus = scene.center
        let links = network.links.filter{$0.owner == focus.id || $0.provider == focus.id}
        let names = Dictionary(network.nodes.map{($0.id,$0.name)},uniquingKeysWith:{a,_ in a})
        return HStack(spacing:12) {
            VStack(alignment:.leading,spacing:3) {
                Text(focus.name).font(.system(size:14,weight:.semibold)).lineLimit(1)
                Text(focus.detail).font(.system(size:12)).lineLimit(1).opacity(0.8)
                    .truncationMode(.middle).help(focus.detail)
            }
            Spacer(minLength:0)
            Action(title:"查看关系 · "+String(links.count),symbol:"list.bullet"){showingLines = true}
                .disabled(links.isEmpty)
                .popover(isPresented:$showingLines) {
                    ScrollView {
                        LazyVStack(alignment:.leading,spacing:8) {
                            ForEach(Array(links.enumerated()),id:\.offset) {_,edge in
                                let direct = edge.owner == focus.id
                                let neighbor = direct ? edge.provider:edge.owner
                                let name = names[neighbor] ?? neighbor
                                let label = !direct && edge.kind == "required" ? "被依赖":edge.label
                                Button {
                                    showingLines = false
                                    choose(neighbor)
                                } label:{
                                    VStack(alignment:.leading,spacing:4) {
                                        Text(label+" · "+name).fontWeight(.medium)
                                        Text(edge.source).font(.caption).opacity(0.8)
                                            .fixedSize(horizontal:false,vertical:true)
                                    }.frame(maxWidth:.infinity,alignment:.leading).padding(6)
                                }.buttonStyle(Feedback())
                                Divider()
                            }
                        }.padding(12)
                    }.frame(width:374,height:min(320,CGFloat(links.count)*87+24))
                }
            if let open,(local && !focus.id.hasPrefix("requirement:")) || (!local && focus.project != nil) {
                Action(title:local ? "在访达显示":"打开项目",symbol:local ? "folder":"arrow.right"){open(focus)}
            }
        }.frame(height:44)
    }

    var body:some View {
        if let scene = StarLayout(network,focus:selected,limit:limit,includeOptional:optional) {
            VStack(spacing:10) {
                toolbar(scene)
                StarViewport(scene:scene,zoom:$scale,reset:reset,select:choose)
                legend(scene)
                footer(scene)
            }.onChange(of:limit){_ in choose(scene.center.id)}
        }
    }
}

private struct StarViewport:View {
    @Environment(\.workbench) private var style
    let scene:StarLayout
    @Binding var zoom:CGFloat
    let reset:Int
    let select:(String)->Void
    @State private var offset = CGSize.zero
    @GestureState private var drag = CGSize.zero
    @GestureState private var pinch:CGFloat = 1
    @State private var hover:String?
    private func bounded(_ value:CGFloat)->CGFloat {min(6,max(0.35,value))}
    private func change(_ ratio:CGFloat) {withAnimation(style.fade){zoom = bounded(zoom*ratio)}}

    private func node(_ item:ModNetwork.Node)->some View {
        let focused = scene.center.id == item.id
        let role = scene.roles[item.id] ?? .optional
        let shape = RoundedRectangle(cornerRadius:11)
        return Button {select(item.id)} label:{
            HStack(spacing:6) {
                if let icon = item.localIcon,let image = NSImage(data:icon) {
                    Image(nsImage:image).resizable().scaledToFit().frame(width:23,height:23)
                } else {
                    Text(String(item.name.prefix(1)).uppercased()).font(.system(size:14,weight:.semibold))
                        .frame(width:23,height:23).background(role.tint.opacity(0.22),in:RoundedRectangle(cornerRadius:5))
                }
                Text(item.name).font(.system(size:12.5,weight:focused ? .semibold:.medium)).lineLimit(2)
                    .multilineTextAlignment(.leading).frame(maxWidth:.infinity,alignment:.leading)
            }.padding(.horizontal,8).frame(width:StarLayout.card.width,height:StarLayout.card.height)
                .background(style.paper,in:shape)
                .shadow(color:role.tint.opacity(focused ? 0.38:0.10),radius:6)
                .overlay(shape.fill(role.tint.opacity(focused ? 0.24:hover == item.id ? 0.18:0.065)))
                .overlay(shape.strokeBorder(role.tint.opacity(focused ? 1:0.76),lineWidth:focused ? 2:1.2))
                .scaleEffect(hover == item.id && style.motion ? 1.045:1)
                .animation(style.fade,value:hover)
        }.buttonStyle(Feedback()).foregroundStyle(style.ink)
            .help(item.name+"\n"+item.detail+"\n"+role.rawValue)
            .accessibilityLabel(item.name+" · "+role.rawValue)
            .accessibilityAddTraits(focused ? .isSelected:[])
            .onHover{inside in if inside {hover = item.id} else if hover == item.id {hover = nil}}
    }

    private func edge(_ edge:ModNetwork.Link,from a:CGPoint,to b:CGPoint,scale:CGFloat,context:inout GraphicsContext) {
        let dx = b.x-a.x,dy = b.y-a.y
        let length = hypot(dx,dy)
        guard length > 0 else {return}
        let x = dx/length,y = dy/length
        let radius = min(StarLayout.card.width/2/max(0.001,abs(x)),StarLayout.card.height/2/max(0.001,abs(y)))*scale
        let head = CGPoint(x:b.x-x*radius,y:b.y-y*radius)
        let tint = edge.conflict || edge.kind == "missing" ? StarLayout.Role.problem.tint:
            edge.kind == "alternative" ? .orange:edge.kind == "optional" ? .gray:
            edge.provider == scene.center.id ? StarLayout.Role.dependent.tint:StarLayout.Role.required.tint
        let strong = edge.owner == scene.center.id || edge.provider == scene.center.id
        let w = min(2.8,max(0.9,scale*(strong ? 2.3:1.55)))
        var line = Path()
        line.move(to:.init(x:a.x+x*radius,y:a.y+y*radius))
        line.addLine(to:head)
        context.stroke(line,with:.color(tint.opacity(strong ? 0.96:0.58)),
                       style:StrokeStyle(lineWidth:w,lineCap:.round,dash:edge.uncertain ? [4,4]:[]))
        if edge.directed {
            let l = min(scale*9,max(2,length-2*radius)),wing = l*0.48
            var tip = Path()
            tip.move(to:head)
            tip.addLine(to:.init(x:head.x-x*l-y*wing,y:head.y-y*l+x*wing))
            tip.addLine(to:.init(x:head.x-x*l+y*wing,y:head.y-y*l-x*wing))
            tip.closeSubpath()
            context.fill(tip,with:.color(tint))
        }
    }

    var body:some View {
        GeometryReader {box in
            let fitted = min(1,min((box.size.width-20)/scene.extent.width,(box.size.height-20)/scene.extent.height))
            let scale = max(0.05,fitted*bounded(zoom*pinch))
            let x = box.size.width/2+offset.width+drag.width
            let y = box.size.height/2+offset.height+drag.height
            let points = scene.points.mapValues{CGPoint(x:x+$0.x*scale,y:y+$0.y*scale)}
            ZStack(alignment:.topLeading) {
                Canvas {context,_ in
                    for link in scene.links {
                        if let a = points[link.owner],let b = points[link.provider] {
                            edge(link,from:a,to:b,scale:scale,context:&context)
                        }
                    }
                }
                ForEach(scene.nodes) {item in
                    if let point = points[item.id] {
                        node(item).scaleEffect(scale).position(point)
                    }
                }
            }.frame(width:box.size.width,height:box.size.height)
                .contentShape(Rectangle())
                .simultaneousGesture(DragGesture(minimumDistance:5).updating($drag){value,state,_ in state = value.translation}
                    .onEnded{v in offset.width += v.translation.width;offset.height += v.translation.height})
                .simultaneousGesture(MagnificationGesture().updating($pinch){value,state,_ in state = value}
                    .onEnded{value in zoom = bounded(zoom*value)})
                .onChange(of:reset){_ in withAnimation(style.spring){offset = .zero}}
        }
        .background(style.ink.opacity(0.045))
        .clipShape(RoundedRectangle(cornerRadius:12))
        .overlay(RoundedRectangle(cornerRadius:12).strokeBorder(style.border))
        .overlay(alignment:.bottomTrailing) {
            HStack(spacing:3) {
                IconAction(symbol:"minus",help:"缩小",size:28){change(1/1.2)}.keyboardShortcut("-",modifiers:.command)
                IconAction(symbol:"scope",help:"适应窗口",size:28){withAnimation(style.spring){offset = .zero;zoom = 1}}
                IconAction(symbol:"plus",help:"放大",size:28){change(1.2)}.keyboardShortcut("=",modifiers:.command)
            }.padding(4).background(style.paper,in:RoundedRectangle(cornerRadius:10)).padding(9)
        }
    }
}
