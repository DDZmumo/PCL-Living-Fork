// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

enum GlassPolicy {
    static func enabled(requested:Bool,reduceTransparency:Bool,increaseContrast:Bool) -> Bool {
        requested && !reduceTransparency && !increaseContrast
    }
}

private struct NativeGlassKey:EnvironmentKey {static let defaultValue=false}
extension EnvironmentValues {
    var nativeGlass:Bool {
        get {self[NativeGlassKey.self]}
        set {self[NativeGlassKey.self]=newValue}
    }
}

// AppKit composites the material behind this window. No screen capture or
// timers. Keep the native view separate from the SwiftUI wallpaper filters.
struct NativeGlass:NSViewRepresentable {
    let material:NSVisualEffectView.Material
    let radius:CGFloat
    @Environment(\.colorScheme) private var scheme

    final class Surface:NSVisualEffectView {
        // Backgrounds must never claim a click or initiate a window drag.
        override func hitTest(_ point:NSPoint) -> NSView? {nil}
        override var mouseDownCanMoveWindow:Bool {false}
        var corner:CGFloat = -1
    }

    func makeNSView(context:Context) -> Surface {
        let surface=Surface()
        surface.blendingMode = .behindWindow
        surface.state = .active
        surface.setAccessibilityElement(false)
        return surface
    }
    func updateNSView(_ surface:Surface,context:Context) {
        if surface.material != material {surface.material=material}
        let theme:NSAppearance.Name=scheme == .dark ? .darkAqua:.aqua
        if surface.appearance?.name != theme {surface.appearance=NSAppearance(named:theme)}
        guard surface.corner != radius else {return}
        surface.corner=radius
        guard radius>0 else {surface.maskImage=nil;return}
        // Stretch the middle instead of regenerating a window-sized mask
        // on every frame of sidebar expansion or live resize.
        let r=ceil(radius)
        let mask=NSImage(size:NSSize(width:2*r+1,height:2*r+1),flipped:false) {rect in
            NSColor.white.setFill()
            NSBezierPath(roundedRect:rect,xRadius:r,yRadius:r).fill()
            return true
        }
        mask.capInsets=NSEdgeInsets(top:r,left:r,bottom:r,right:r)
        mask.resizingMode = .stretch
        surface.maskImage=mask
    }
}

// The clear and frosted portions share a coordinate system, so a feature
// in the picture stays in place when the sidebar expands or changes width.
private struct WallpaperRegion:Shape {
    let panel:CGRect
    let corner:CGFloat
    let style:RoundedCornerStyle
    let inside:Bool
    func path(in rect:CGRect) -> Path {
        var path=inside ? Path():Path(rect)
        path.addPath(RoundedRectangle(cornerRadius:corner,style:style).path(in:panel))
        return path
    }
}

struct WindowSurface:View {
    @Environment(\.nativeGlass) private var enabled
    let size:CGSize
    let radius:CGFloat
    let panel:CGRect?
    var panelRadius:CGFloat=12
    var style:RoundedCornerStyle = .continuous

    var body:some View {
        ZStack {
            if enabled {
                NativeGlass(material:.underWindowBackground,radius:radius)
                    .accessibilityHidden(true)
                if let panel,!panel.isEmpty {
                    // AppKit samples the desktop, not the launcher's own image.
                    // Keep the local picture visible over that live material.
                    ClassicBackdrop(size:size,overGlass:true)
                        .clipShape(WallpaperRegion(panel:panel,corner:panelRadius,style:style,inside:false),style:FillStyle(eoFill:true))
                    ClassicBackdrop(size:size,frosted:true,overGlass:true)
                        .clipShape(WallpaperRegion(panel:panel,corner:panelRadius,style:style,inside:true))
                } else {
                    ClassicBackdrop(size:size,overGlass:true)
                }
            } else {
                ClassicBackdrop(size:size)
            }
        }.frame(width:size.width,height:size.height).allowsHitTesting(false)
    }
}

// The navigation rail and its account button are separate islands. Keeping
// two small masks preserves the original transparent gap between them.
struct GlassRailBackground:ViewModifier {
    @Environment(\.nativeGlass) private var enabled
    @EnvironmentObject private var desk:Desk
    let chrome:Color

    func body(content:Content) -> some View {
        let tint=enabled ? 0.18+0.54*desk.prefs.uiPanelOpacity/1000:1
        content.modifier(GlassShape(fill:chrome.opacity(tint)))
            .background {
                if enabled {
                    NativeGlass(material:.sidebar,radius:12)
                        .allowsHitTesting(false).accessibilityHidden(true)
                }
            }
    }
}
