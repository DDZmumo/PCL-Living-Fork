// SPDX-License-Identifier: MPL-2.0
// In-process checks in the isolated capture build. Never post to the system event tap.
import AppKit

@MainActor final class MapInteraction {
    let w:NSWindow
    let model:Desk
    let out:URL
    private(set) var failures=0
    init(_ window:NSWindow,_ desk:Desk,_ output:URL){w=window;model=desk;out=output}
    private func check(_ name:String,_ state:Bool) {
        print(state ? "PASS":"FAILED",name)
        if !state {failures+=1}
        fflush(stdout)
    }
    private func pause(_ ms:UInt64) async {try? await Task.sleep(nanoseconds:ms*1_000_000)}
    static func find(_ v:NSView?) -> MapCanvas? {
        if let map=v as? MapCanvas {return map}
        for child in v?.subviews ?? [] {if let a=find(child){return a}}
        return nil
    }
    static func coversView(_ m:MapCanvas) -> Bool {
        guard let picture=m.picture,picture.camera==m.camera else {return false}
        let side=Double(picture.image.width)*picture.pixelScale/m.camera.scale
        let offset=m.camera.offset(of:picture.center)
        return side+0.51>=max(m.bounds.width+abs(offset.x)*2,m.bounds.height+abs(offset.y)*2)
    }
    private func wait(_ label:String,_ ready:@escaping (MapCanvas)->Bool) async -> MapCanvas? {
        for _ in 0..<180 {
            if let m=Self.find(w.contentView),ready(m) {check(label,true);return m}
            await pause(70)
        }
        check(label,false)
        return nil
    }
    private func shot(_ label:String) async {
        await pause(250)
        guard let v=w.contentView,let rep=v.bitmapImageRepForCachingDisplay(in:v.bounds) else {return}
        v.cacheDisplay(in:v.bounds,to:rep)
        if let bytes=rep.representation(using:.png,properties:[:]) {try? bytes.write(to:out.plus(label+".png"))}
    }
    private func point(_ m:MapCanvas,_ dx:CGFloat=0,_ dy:CGFloat=0)->CGPoint {
        m.convert(CGPoint(x:m.bounds.midX+dx,y:m.bounds.midY+dy),to:nil)
    }
    private func mouse(_ type:NSEvent.EventType,_ p:CGPoint,flags:NSEvent.ModifierFlags=[]) {
        guard let event=NSEvent.mouseEvent(with:type,location:p,modifierFlags:flags,timestamp:ProcessInfo.processInfo.systemUptime,
                                          windowNumber:w.windowNumber,context:nil,eventNumber:0,clickCount:1,pressure:1) else {return}
        w.sendEvent(event)
    }
    private func click(_ x:CGFloat,_ y:CGFloat) async {
        guard let root=w.contentView else {return}
        let point=CGPoint(x:x,y:root.bounds.height-y)
        for type in [NSEvent.EventType.leftMouseDown,.leftMouseUp] {
            guard let e=NSEvent.mouseEvent(with:type,location:point,modifierFlags:[],
                timestamp:ProcessInfo.processInfo.systemUptime,windowNumber:w.windowNumber,context:nil,
                eventNumber:0,clickCount:1,pressure:1) else {return}
            NSApp.postEvent(e,atStart:false)
        }
        await pause(180)
    }
    private func key(_ character:String,_ code:UInt16) async {
        guard let e=NSEvent.keyEvent(with:.keyDown,location:.zero,modifierFlags:[],
             timestamp:ProcessInfo.processInfo.systemUptime,windowNumber:w.windowNumber,context:nil,
             characters:character,charactersIgnoringModifiers:character,isARepeat:false,keyCode:code) else {return}
        w.sendEvent(e)
        await pause(100)
    }
    private func wheel(_ m:MapCanvas,_ amount:Int32,dx:CGFloat=0,dy:CGFloat=0,precise:Bool=false) {
        let p=point(m,dx,dy)
        guard let cg=CGEvent(scrollWheelEvent2Source:nil,units:precise ? .pixel:.line,wheelCount:1,wheel1:amount,wheel2:0,wheel3:0) else {return}
        let q=w.convertPoint(toScreen:p)
        cg.location=CGPoint(x:q.x,y:(NSScreen.screens.first?.frame.maxY ?? 0)-q.y)
        cg.setIntegerValueField(.mouseEventWindowUnderMousePointer,value:Int64(w.windowNumber))
        cg.setIntegerValueField(.mouseEventWindowUnderMousePointerThatCanHandleThisEvent,value:Int64(w.windowNumber))
        guard let event=NSEvent(cgEvent:cg) else {return}
        if event.window == nil,let root=w.contentView {
            // Unlike real NSWindow events, an in-process CGEvent has no
            // window and uses global coordinates. Hit-test in the parent
            // coordinate space before sending it to the system-selected view.
            let windowPoint=w.convertPoint(fromScreen:event.locationInWindow)
            let point=root.superview?.convert(windowPoint,from:nil) ?? windowPoint
            guard let hit=root.hitTest(point),hit===m else {check("wheel target inside canvas",false);return}
            hit.scrollWheel(with:event)
        } else {w.sendEvent(event)}
    }
    private func drag(_ m:MapCanvas,rotate:Bool=false,shift:Bool=false) async {
        let flags:NSEvent.ModifierFlags=shift ? [.shift]:[]
        mouse(rotate ? .rightMouseDown:.leftMouseDown,point(m),flags:flags)
        await pause(30)
        for step in 1...6 {
            mouse(rotate ? .rightMouseDragged:.leftMouseDragged,point(m,CGFloat(step*8),CGFloat(step*3)),flags:flags)
            await pause(28)
        }
        mouse(rotate ? .rightMouseUp:.leftMouseUp,point(m,48,18),flags:flags)
        await pause(80)
    }
    func run() async {
        w.ignoresMouseEvents=false
        w.setContentSize(NSSize(width:1110,height:840))
        model.prefs.modern=true
        model.areaOther="ItemExplorer"
        model.change(.more)
        defer {print("Map interaction failures",failures)}
        guard let m=await wait("seed initially rendered",{ $0.picture != nil }) else {await shot("map-miss");return}
        check("first frame fills the measured viewport",Self.coversView(m))
        let initial=m.camera,initialOrigin=w.frame.origin
        print("Canvas",m.bounds.size,m.visibleRect,"initial",initial)
        check("map accepts the drag instead of the background",!m.mouseDownCanMoveWindow)
        if let root=w.contentView {
            let target=root.hitTest(root.superview?.convert(point(m),from:nil) ?? point(m))
            print("Map hit test",String(describing:target))
            check("native map hit target",target===m)
        }
        let scroll=m.enclosingScrollView?.contentView.bounds.origin
        await shot("map-overview")
        await drag(m)
        check("pan moves terrain",abs(m.camera.x-initial.x+48*initial.scale)<0.01 && abs(m.camera.z-initial.z+18*initial.scale)<0.01)
        check("drag never moves window",w.frame.origin==initialOrigin)
        let anchor=CGPoint(x:36,y:-28)
        let before=m.camera.ground(anchor)
        wheel(m,1,dx:anchor.x,dy:anchor.y)
        await pause(110)
        let after=m.camera.ground(anchor)
        print("First wheel",m.camera)
        check("wheel zoom",m.camera.scale<initial.scale)
        check("cursor fixed",hypot(after.x-before.x,after.y-before.y)<0.01)
        guard m.camera.scale<initial.scale else {await shot("map-miss-wheel");return}
        let zoomFocus=CGPoint(x:151,y:96),worldFocus=m.camera.ground(CGPoint(x:151,y:96))
        var stages=Set([m.camera.scale])
        for _ in 0..<6 {
            wheel(m,1,dx:151,dy:96);await pause(48);stages.insert(m.camera.scale)
        }
        check("multiple intermediate scales",stages.count>=5)
        for _ in 0..<12 {
            if m.camera.scale<0.19 {break}
            wheel(m,1,dx:151,dy:96);await pause(38)
        }
        guard let _=await wait("enter real 3D frame",{$0.camera.threeD && $0.picture?.camera==$0.camera && ($0.picture?.image.width ?? 0)>224}) else {
            await shot("map-miss-volume");return
        }
        check("3D frame covers the entire tall viewport",Self.coversView(m))
        let focused=m.camera.ground(zoomFocus)
        check("same ground point across 3D transition",hypot(focused.x-worldFocus.x,focused.y-worldFocus.y)<0.01)
        check("page stays put over map",m.enclosingScrollView?.contentView.bounds.origin==scroll)
        await shot("map-3d")
        let heading=m.camera.yaw
        await drag(m,rotate:true)
        check("right drag rotates",abs(m.camera.yaw-heading)>10)
        await drag(m,shift:true)
        check("shift drag rotates",abs(m.camera.yaw-heading)>20)
        _=await wait("rotated image arrives",{$0.picture?.camera==$0.camera && ($0.picture?.image.width ?? 0)>224})
        check("rotated 3D frame still fills the canvas",Self.coversView(m))
        await shot("map-orbit")
        let c=m.camera
        await drag(m)
        check("3D pan and stable window",m.camera.x != c.x && w.frame.origin==initialOrigin)
        await key("n",45)
        check("N faces north",m.camera.yaw==0)
        for _ in 0..<12 {
            if !m.camera.threeD {break}
            wheel(m,-1);await pause(40)
        }
        _=await wait("back to plan",{!$0.camera.threeD && $0.camera==$0.picture?.camera})
        let old=m.camera
        wheel(m,12,precise:true)
        await pause(120)
        check("precise trackpad zoom",m.camera.scale<old.scale)
        check("no window drift",w.frame.origin==initialOrigin)
        w.setContentSize(NSSize(width:1080,height:660))
        _=await wait("standard frame fills the map after resize",{Self.coversView($0)})
        check("standard window shows the whole map",m.visibleRect.size==m.bounds.size)
        await shot("map-standard")
        // Locate the workbench controls against the native map, including
        // when the window has been moved or the left navigation has changed.
        func clickMap(right:CGFloat,fromTop:CGFloat) async {
            let p=m.convert(CGPoint(x:m.bounds.maxX-right,y:fromTop),to:nil)
            await click(p.x,(w.contentView?.bounds.height ?? 0)-p.y)
        }
        let scale=m.camera.scale
        await clickMap(right:129,fromTop:m.bounds.maxY-32)
        check("minus button zooms out",abs(m.camera.scale-scale*ExplorerCamera.step)<0.0001)
        await clickMap(right:32,fromTop:m.bounds.maxY-32)
        check("plus button zooms in",abs(m.camera.scale-scale)<0.0001)
        await clickMap(right:77,fromTop:30)
        _=await wait("direct 3D button",{$0.camera.threeD && $0.camera==$0.picture?.camera && ($0.picture?.image.width ?? 0)>224})
        w.setContentSize(NSSize(width:964,height:544))
        await pause(250)
        _=await wait("compact frame fills the map after resize",{Self.coversView($0) && ($0.picture?.image.width ?? 0)>224})
        let compactOrigin=w.frame.origin
        check("compact window shows the whole map",m.visibleRect.size==m.bounds.size)
        await shot("map-compact")
        let compactScale=m.camera.scale
        wheel(m,1)
        await drag(m)
        check("compact window drag and zoom",m.camera.scale<compactScale && w.frame.origin==compactOrigin)
        model.change(.home)
        await pause(220)
        check("map removed on leaving",Self.find(w.contentView)==nil)
        w.setContentSize(NSSize(width:1080,height:660))
        model.prefs.modern=false
        model.change(.more)
        guard let classic=await wait("classic map rendered",{$0.picture != nil}) else {return}
        let origin=w.frame.origin,oldCamera=classic.camera
        check("classic window shows the whole map",classic.visibleRect.size==classic.bounds.size && Self.coversView(classic))
        await drag(classic)
        wheel(classic,1)
        await pause(160)
        check("classic drag and zoom",oldCamera.x != classic.camera.x && oldCamera.scale>classic.camera.scale && w.frame.origin==origin)
        model.change(.home)
        await pause(300)
    }
}
