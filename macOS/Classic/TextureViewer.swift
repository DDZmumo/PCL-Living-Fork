// SPDX-License-Identifier: MPL-2.0
// SceneKit adapter for the existing LF skin library preview. Part dimensions and UV
// layout follow modern/Main/Glass/GlassSkinRender.cs, © 2026 PCL Living Fork contributors.
import AppKit
import Metal
import SceneKit
import SwiftUI

struct LFTextureViewer:NSViewRepresentable {
    let skin:URL?
    let cape:URL?
    let slim:Bool
    let back:Bool

    final class Viewer:NSImageView {
        private let renderer = SCNRenderer(device:MTLCreateSystemDefaultDevice(),options:nil)
        let scene = SCNScene()
        var subject = SCNNode()
        var key = ""
        override var mouseDownCanMoveWindow:Bool {false}
        override var intrinsicContentSize:NSSize {NSSize(width:162,height:206)}
        func setup(camera:SCNNode) {
            imageScaling = .scaleProportionallyUpOrDown
            scene.background.contents = NSColor.clear
            scene.rootNode.addChildNode(camera)
            scene.rootNode.addChildNode(subject)
            renderer.scene = scene
            renderer.pointOfView = camera
        }
        func refresh() {
            // Only render on input. No continuously running Metal layer in an inactive window.
            let frame = renderer.snapshot(atTime:0,with:CGSize(width:324,height:412),antialiasingMode:.multisampling4X)
            frame.size = intrinsicContentSize
            image = frame
        }
        override func mouseDragged(with event:NSEvent){
            subject.eulerAngles.y += event.deltaX*0.014
            subject.eulerAngles.x = max(-0.72,min(0.72,subject.eulerAngles.x + event.deltaY*0.01))
            refresh()
        }
        override func mouseDown(with event:NSEvent) {}
    }
    func makeNSView(context:Context)->Viewer {
        let view = Viewer(frame:.zero)
        let camera = SCNNode()
        camera.camera = SCNCamera();camera.camera?.usesOrthographicProjection = true
        camera.camera?.orthographicScale = 18.7
        camera.position = SCNVector3(0,0,60)
        view.setup(camera:camera)
        return view
    }
    func updateNSView(_ view:Viewer,context:Context) {
        let target = [skin?.path ?? "",cape?.path ?? "",String(slim),String(back)].joined(separator:"\n")
        guard view.key != target else {return}
        view.key = target
        view.subject.childNodes.forEach{$0.removeFromParentNode()}
        view.subject.eulerAngles = SCNVector3(0.09,back ? 2.7227:-0.34,0)
        let defaultSkin = classic.image("Skins/Steve.png")?.cgImage(forProposedRect:nil,context:nil,hints:nil)
        guard let texture = skin.flatMap({LFFrame.photo($0,maxSize:2048)}) ?? defaultSkin else {return}
        let old = texture.height*2 == texture.width
        let width = slim ? 3:4
        func part(_ u:Int,_ v:Int,_ x:CGFloat,_ y:CGFloat,_ z:CGFloat,_ w:Int,_ h:Int,_ d:Int,_ padding:CGFloat,
                  mirror:Bool = false,cloak:CGImage? = nil) {
            let file = cloak ?? texture
            let bw = CGFloat(w),bh = CGFloat(h),bd = CGFloat(d)
            let box = SCNBox(width:bw+2*padding,height:bh+2*padding,length:bd+2*padding,chamferRadius:0)
            let unit = CGFloat(file.width)/64
            let unitY = cloak == nil ? unit:CGFloat(file.height)/32
            func material(_ x:Int,_ y:Int,_ sx:Int,_ sy:Int) -> SCNMaterial {
                let m = SCNMaterial()
                m.lightingModel = .constant
                let rect = CGRect(x:CGFloat(x)*unit,y:CGFloat(y)*unitY,width:CGFloat(sx)*unit,height:CGFloat(sy)*unitY)
                m.diffuse.contents = file.cropping(to:rect) ?? file
                m.diffuse.magnificationFilter = .nearest
                m.diffuse.minificationFilter = .nearest
                m.diffuse.mipFilter = .none
                m.isDoubleSided = mirror
                return m
            }
            box.materials = [
                material(u+d,v+d,w,h),material(u+d+w,v+d,d,h),material(u+d+w+d,v+d,w,h),
                material(u,v+d,d,h),material(u+d,v,w,d),material(u+d+w,v,w,d)
            ]
            let piece = SCNNode(geometry:box)
            piece.position = SCNVector3(x+bw/2,y+bh/2-16,z+bd/2)
            if mirror {piece.scale.x = -1}
            if cloak != nil {piece.eulerAngles = SCNVector3(0.16,.pi,0);piece.position.z -= 1.1}
            if padding > 0 {piece.renderingOrder = 2}
            view.subject.addChildNode(piece)
        }
        part(0,0,-4,24,-4,8,8,8,0)
        part(16,16,-4,12,-2,8,12,4,0)
        part(40,16,-4-CGFloat(width),12,-2,width,12,4,0)
        part(old ? 40:32,old ? 16:48,4,12,-2,width,12,4,0,mirror:old)
        part(0,16,-4,0,-2,4,12,4,0)
        part(old ? 0:16,old ? 16:48,0,0,-2,4,12,4,0,mirror:old)
        part(32,0,-4,24,-4,8,8,8,0.5)
        if !old {
            part(16,32,-4,12,-2,8,12,4,0.25)
            part(40,32,-4-CGFloat(width),12,-2,width,12,4,0.25)
            part(48,48,4,12,-2,width,12,4,0.25)
            part(0,32,-4,0,-2,4,12,4,0.25)
            part(0,48,0,0,-2,4,12,4,0.25)
        }
        if let cape,let image = LFFrame.photo(cape,maxSize:2048) {part(0,0,-5,8,-3.1,10,16,1,0,cloak:image)}
        view.refresh()
    }
}
