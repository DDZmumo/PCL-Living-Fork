// SPDX-License-Identifier: MPL-2.0
// Only compiled into the preview. Inspect our own NSViews, never the desktop.
import AppKit

@MainActor enum GlassInteraction {
    static func surfaces(_ root:NSView?) -> [NativeGlass.Surface] {
        guard let root else {return []}
        if let surface=root as? NativeGlass.Surface {return [surface]}
        return root.subviews.flatMap{surfaces($0)}
    }
    // Sample small text-free areas of the bundled wallpaper, not the desktop.
    // Normalize by image size to support both standard and Retina displays.
    private static func sample(_ image:NSBitmapImageRep,_ x:Double,_ y:Double) -> SIMD3<Double>? {
        var sum=SIMD3<Double>.zero
        var count=0.0
        for dx in -3...3 {
            for dy in -3...3 {
                let px=Int(x*Double(image.pixelsWide))+dx
                let py=Int(y*Double(image.pixelsHigh))+dy
                guard let c=image.colorAt(x:px,y:py)?.usingColorSpace(.sRGB) else {return nil}
                sum += SIMD3(c.redComponent,c.greenComponent,c.blueComponent)
                count+=1
            }
        }
        return sum/count
    }
    static func run(_ w:NSWindow,_ model:Desk,_ output:URL,_ shot:@MainActor (String,Screen,UInt64) async -> Void) async -> Int {
        var failures=0
        func verify(_ condition:Bool,_ label:String) {
            print(condition ? "PASS":"FAILED",label)
            if !condition {failures+=1}
        }
        @MainActor func inspect(_ label:String,_ page:Screen) async {
            await shot(label,page,460_000_000)
            let views=surfaces(w.contentView)
            let accessible=NSWorkspace.shared.accessibilityDisplayShouldReduceTransparency ||
                NSWorkspace.shared.accessibilityDisplayShouldIncreaseContrast
            guard model.prefs.nativeGlass && !accessible else {
                verify(views.isEmpty,label+" fully removes native effects")
                return
            }
            // A working NSVisualEffectView can still be almost uniformly gray
            // if the local image is hidden beneath the sidebar. Check the output.
            if label=="glass-settings-dark" || label=="glass-settings-light" || label=="glass-compact-settings" {
                guard let bytes=try? Data(contentsOf:output.plus(label+".png")),
                      let image=NSBitmapImageRep(data:bytes),
                      let top=sample(image,0.265,0.18),
                      let lower=sample(image,0.265,0.83),
                      let glow=sample(image,0.177,0.81)
                else {verify(false,label+" missing sidebar pixels");return}
                if model.prefs.light {
                    verify(top.z-glow.z>0.04 && top.x-glow.x>0.03,label+" light wallpaper variation")
                } else {
                    verify(top.z-top.x>0.115,label+" retains blue hue")
                    if label=="glass-settings-dark" {
                        verify(lower.z-top.z>0.065 && glow.y-top.y>0.07,label+" dark wallpaper variation")
                    }
                }
            }
            let modern=model.prefs.modern
            let nav=views.filter{$0.material == .sidebar}
            let background=views.filter{$0.material == .underWindowBackground}
            verify(nav.count==(modern ? 2:0) && background.count==1 && views.count==nav.count+1,label+" material count")
            verify(views.allSatisfy{$0.blendingMode == .behindWindow && $0.state == .active && $0.window===w &&
                !$0.isHiddenOrHasHiddenAncestor && !$0.visibleRect.isEmpty && $0.alphaValue==1},label+" live behind-window views")
            verify(views.allSatisfy{$0.hitTest(CGPoint(x:$0.frame.midX,y:$0.frame.midY))==nil && !$0.mouseDownCanMoveWindow},
                   label+" pass-through mouse handling")
            let appearance:NSAppearance.Name=model.prefs.light ? .aqua:.darkAqua
            verify(views.allSatisfy{$0.effectiveAppearance.bestMatch(from:[.aqua,.darkAqua])==appearance},label+" theme")
            verify(nav.allSatisfy{$0.bounds.width==GlassLayout.value("RailCollapsedWidth") && $0.maskImage != nil} &&
                background.first.map{$0.bounds.width>700 && $0.bounds.height>448 && (($0.maskImage != nil)==modern)}==true,
                label+" resized material and masks")
        }
        verify(!w.isOpaque && w.backgroundColor.alphaComponent==0,"transparent window")
        verify(model.prefs.nativeGlass,"enabled on first launch")
        model.prefs.modern=true;model.prefs.light=false
        await inspect("glass-dark",.home)
        model.areaSettings="ItemUI"
        await inspect("glass-settings-dark",.settings)
        w.setContentSize(NSSize(width:964,height:544))
        await inspect("glass-compact-settings",.settings)
        w.setContentSize(NSSize(width:1080,height:660))
        model.prefs.light=true
        await inspect("glass-settings-light",.settings)
        await inspect("glass-light",.home)
        model.prefs.workbenchBackgroundOpacity=300;model.prefs.uiPanelOpacity=500
        await inspect("glass-wallpaper",.home)
        model.areaSettings="ItemUI"
        await inspect("glass-settings",.settings)
        model.prefs.nativeGlass=false
        await inspect("glass-off",.settings)
        model.prefs.nativeGlass=true
        model.prefs.uiBackgroundMode=1
        w.setContentSize(NSSize(width:964,height:544))
        await inspect("glass-compact",.home)
        model.prefs.modern=false;model.prefs.light=false;model.prefs.uiBackgroundMode=0
        w.setContentSize(NSSize(width:1080,height:660))
        await inspect("glass-classic",.home)
        model.prefs.nativeGlass=false
        await inspect("glass-classic-off",.home)
        model.prefs.nativeGlass=true;model.prefs.modern=true
        await inspect("glass-restored",.home)
        verify(model.prefs.selected==model.library.first?.id && model.accountLabel=="Steve","game and account retained")
        return failures
    }
}
