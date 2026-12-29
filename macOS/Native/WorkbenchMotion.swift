// SPDX-License-Identifier: MPL-2.0
import SwiftUI

// GlassLauncherView.PageSpring, ApplyPageTransition and ApplyAccountWorkspace.
// Each phase is a function of the same spring position so an interrupted
// transition retargets without scheduling timers or dropping frames.
enum WorkbenchMotion {
    static let page = Animation.spring(response:0.46,dampingFraction:0.86)
    static let side = Animation.spring(response:0.42,dampingFraction:0.80)
    static let selection = Animation.spring(response:0.30,dampingFraction:0.82)
    static let rail = Animation.spring(response:0.40,dampingFraction:0.78)
    static func smooth(_ value:Double)->Double {
        let t = max(0,min(1,value))
        return t*t*(3-2*t)
    }
    struct Pose {
        let opacity,scale,y:Double
        static func enter(_ value:Double,_ direction:Double = 1)->Self {
            let travel = min(1.10,max(0,(value-0.34)/0.66))
            return .init(opacity:smooth((value-0.34)/0.52),scale:0.97+0.03*travel,y:22*direction*(1-travel))
        }
        static func leave(_ value:Double,_ direction:Double = 1)->Self {
            let exit = min(1,max(0,value/0.68))
            let recede = 1-(1-exit)*(1-exit)
            return .init(opacity:1-smooth(exit),scale:1-0.06*recede,y: -16*direction*recede)
        }
        static func account(_ value:Double,side:Bool)->Self {
            let fade = min(1,max(0,(value-0.3)/0.55))
            let travel = min(1.12,max(0,(value-0.3)/0.7))
            return .init(opacity:1-(1-fade)*(1-fade),scale:side ? 1:0.97+0.03*min(1,travel),y:(side ? 56:22)*(1-travel))
        }
    }
    struct PageLayer:AnimatableModifier {
        var animatableData:Double
        let entering:Bool
        let direction:Double
        func body(content:Content)->some View {
            let pose = entering ? Pose.enter(animatableData,direction):Pose.leave(animatableData,direction)
            content.scaleEffect(pose.scale).offset(y:pose.y).opacity(pose.opacity)
        }
    }
    static func swap(direction:Double)->AnyTransition {
        .asymmetric(insertion:.modifier(active:PageLayer(animatableData:0,entering:true,direction:direction),
                                        identity:PageLayer(animatableData:1,entering:true,direction:direction)),
                    removal:.modifier(active:PageLayer(animatableData:1,entering:false,direction:direction),
                                      identity:PageLayer(animatableData:0,entering:false,direction:direction)))
    }
    struct AccountLayer:AnimatableModifier {
        var animatableData:Double
        let side:Bool
        func body(content:Content)->some View {
            let pose = Pose.account(animatableData,side:side)
            content.scaleEffect(pose.scale).offset(y:pose.y).opacity(pose.opacity)
        }
    }
    static func reveal(side:Bool)->AnyTransition {
        .modifier(active:AccountLayer(animatableData:0,side:side),identity:AccountLayer(animatableData:1,side:side))
    }
    struct Underlay:AnimatableModifier {
        var animatableData:Double
        func body(content:Content)->some View {
            let fade = min(1,max(0,animatableData/0.38))
            content.opacity(1-smooth(fade)).offset(y:24*fade)
        }
    }
}

extension Page {
    var sidebarID:String {
        switch self {
        case .home:return "home"
        case .library:return "library"
        case .instance(let id,_):return "instance/"+id
        case .download,.install:return "download"
        case .project:return "project"
        case .tools(.tasks):return "tasks"
        default:return section.rawValue
        }
    }
    private var order:Int {
        switch self {
        case .home:return 0
        case .library:return 1
        case .instance(_,let x):return 2+InstancePane.allCases.firstIndex(of:x)!
        case .download(let x):return ContentType.allCases.firstIndex(of:x)!
        case .install,.project:return 20
        case .settings(let x):return SettingsPane.allCases.firstIndex(of:x)!
        case .tools(let x):return Tool.allCases.firstIndex(of:x)!
        default:return 0
        }
    }
    func travel(from old:Page)->Double {
        if section == old.section {return order < old.order ? -1:1}
        return SectionID.allCases.firstIndex(of:section)! < SectionID.allCases.firstIndex(of:old.section)! ? -1:1
    }
}

extension View {
    func glassInput()->some View {
        textFieldStyle(.plain).padding(.horizontal,12).frame(minHeight:34)
            .background(.primary.opacity(0.065),in:RoundedRectangle(cornerRadius:8))
            .overlay(RoundedRectangle(cornerRadius:8).strokeBorder(.primary.opacity(0.13)).allowsHitTesting(false))
    }
}
