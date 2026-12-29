// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

enum ExplorerInput {
    case zoom(Double,CGPoint)
    case pan(CGPoint)
    case orbit(Double)
    case north
    case finish
}

/// The native map is the hit target. NSWindow must not interpret a map
/// drag as dragging the launcher's otherwise movable background.
struct MapSurface:NSViewRepresentable {
    let frame:ExplorerFrame?
    let camera:ExplorerCamera
    let input:(ExplorerInput)->Void
    func makeNSView(context:Context) -> MapCanvas {MapCanvas()}
    func updateNSView(_ view:MapCanvas,context:Context) {
        view.input=input
        view.camera=camera
        view.picture=frame
        view.needsDisplay=true
    }
    static func dismantleNSView(_ view:MapCanvas,coordinator:()) {
        view.input=nil;view.picture=nil
    }
}

final class MapCanvas:NSView {
    var input:((ExplorerInput)->Void)?
    var camera=ExplorerCamera()
    var picture:ExplorerFrame?
    private var start:CGPoint?
    private var previous=CGPoint.zero
    private var rotating=false
    private var moved=false
    override var isFlipped:Bool {true}
    override var mouseDownCanMoveWindow:Bool {false}
    override var acceptsFirstResponder:Bool {true}
    override func acceptsFirstMouse(for event:NSEvent?) -> Bool {true}
    override func resetCursorRects() {
        super.resetCursorRects()
        addCursorRect(visibleRect,cursor:moved ? .closedHand:.openHand)
    }
    private func point(_ event:NSEvent) -> CGPoint {
        // A wheel event without a window carries screen coordinates.
        var location=event.locationInWindow
        if let window,event.window == nil {location=window.convertPoint(fromScreen:location)}
        let p=convert(location,from:nil)
        return CGPoint(x:p.x-bounds.midX,y:p.y-bounds.midY)
    }
    override func scrollWheel(with event:NSEvent) {
        if event.phase == .ended || event.momentumPhase == .ended {input?(.finish);return}
        let dy=event.hasPreciseScrollingDeltas ? event.scrollingDeltaY:event.deltaY
        guard dy.isFinite,dy != 0 else {return}
        let steps=event.hasPreciseScrollingDeltas ? dy/38 : (dy>0 ? 1.0:-1.0)*min(4,max(1,abs(dy)))
        input?(.zoom(Double(steps),point(event)))
    }
    override func magnify(with event:NSEvent) {
        let factor=1+Double(event.magnification)
        if factor>0,factor.isFinite,factor != 1 {
            input?(.zoom(log(factor)/log(ExplorerCamera.step),point(event)))
        }
        if event.phase == .ended {input?(.finish)}
    }
    override func mouseDown(with event:NSEvent) {
        window?.makeFirstResponder(self)
        previous=point(event)
        start=previous
        moved=false
        rotating=camera.threeD && (event.type == .rightMouseDown || event.modifierFlags.contains(.shift))
    }
    override func mouseDragged(with event:NSEvent) {
        guard let start else {return}
        let p=point(event)
        if !moved {
            guard hypot(p.x-start.x,p.y-start.y)>=3 else {return}
            moved=true
            window?.invalidateCursorRects(for:self)
        }
        let d=CGPoint(x:p.x-previous.x,y:p.y-previous.y)
        previous=p
        if rotating {input?(.orbit(-Double(d.x)*0.38))}
        else {input?(.pan(d))}
    }
    override func mouseUp(with event:NSEvent) {
        if moved {input?(.finish)}
        moved=false;start=nil
        window?.invalidateCursorRects(for:self)
    }
    override func rightMouseDown(with event:NSEvent) {mouseDown(with:event)}
    override func rightMouseDragged(with event:NSEvent) {mouseDragged(with:event)}
    override func rightMouseUp(with event:NSEvent) {mouseUp(with:event)}
    override func keyDown(with event:NSEvent) {
        guard event.modifierFlags.intersection([.option,.control,.command]).isEmpty else {super.keyDown(with:event);return}
        switch event.charactersIgnoringModifiers?.lowercased() {
        case "n":input?(.north)
        case "+","=":input?(.zoom(1,.zero))
        case "-":input?(.zoom(-1,.zero))
        default:super.keyDown(with:event)
        }
    }
    override func draw(_ dirtyRect:NSRect) {
        guard let picture,let ctx=NSGraphicsContext.current?.cgContext,!bounds.isEmpty else {return}
        // Project the cached frame immediately during gestures. The actual LF
        // renderer supplies the next tiles or newly ray-traced view asynchronously.
        let delta=camera.offset(of:picture.center)
        let side=CGFloat(Double(picture.image.width)*picture.pixelScale/camera.scale)
        let dest=CGRect(x:bounds.midX+delta.x-side/2,y:bounds.midY+delta.y-side/2,width:side,height:side)
        ctx.saveGState()
        ctx.clip(to:bounds)
        ctx.interpolationQuality=picture.camera.threeD ? .medium:.none
        ctx.translateBy(x:dest.minX,y:dest.maxY)
        ctx.scaleBy(x:1,y:-1)
        ctx.draw(picture.image,in:CGRect(origin:.zero,size:dest.size))
        ctx.restoreGState()
    }
}
