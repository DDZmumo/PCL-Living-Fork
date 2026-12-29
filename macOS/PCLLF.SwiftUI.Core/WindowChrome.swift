// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

// A borderless key window keeps AppKit's resizing, Dock and keyboard support
// without reserving a title bar or adding a second set of window controls.
@MainActor final class WorkbenchWindow:NSWindow {
    override var canBecomeKey:Bool {true}
    override var canBecomeMain:Bool {true}
    init(frame:NSRect) {
        super.init(contentRect:frame,styleMask:[.closable,.miniaturizable,.resizable],
                   backing:.buffered,defer:false)
        title = "PCL Living Fork"
        isReleasedWhenClosed = false
        isOpaque = false
        backgroundColor = .clear
        hasShadow = true
        isMovableByWindowBackground = true
        collectionBehavior.insert(.fullScreenPrimary)
        animationBehavior = .none
    }
    override func performClose(_ sender:Any?) {
        // NSWindow's default implementation needs an installed titlebar button.
        guard attachedSheet == nil,delegate?.windowShouldClose?(self) != false else {return}
        close()
    }
    override func cancelOperation(_ sender:Any?) {
        if let dismiss, dismiss() {return}
        super.cancelOperation(sender)
    }
    var dismiss:(()->Bool)?
    private var minimizeAfterFullScreen = false
    func minimizeFromChrome() {
        if styleMask.contains(.fullScreen) {
            minimizeAfterFullScreen = true
            toggleFullScreen(nil)
        } else {miniaturize(nil)}
    }
    func finishedFullScreenExit(_ finished:Bool) {
        guard minimizeAfterFullScreen else {return}
        minimizeAfterFullScreen = false
        if finished {miniaturize(nil)}
    }
}

// GlassLauncherView.xaml uses a 128 × 48 floating surface with three 36pt
// hit targets. Resolve the window from the button itself, even during focus changes.
struct WindowControls:NSViewRepresentable {
    let dark:Bool
    let motion:Bool
    let toggleTheme:()->Void

    final class Control:NSButton {
        enum Command:Int, CaseIterable {case theme, minimize, close}
        let command:Command
        var dark = false
        var motion = true
        var toggleTheme:(()->Void)?
        private var area:NSTrackingArea?
        private let hoverLayer = CALayer()
        init(_ command:Command) {
            self.command = command
            super.init(frame:NSRect(x:6+command.rawValue*40,y:6,width:36,height:36))
            title = ""
            isBordered = false
            wantsLayer = true
            hoverLayer.cornerRadius = 8
            hoverLayer.opacity = 0
            hoverLayer.frame = bounds
            layer?.addSublayer(hoverLayer)
            setButtonType(.momentaryChange)
            focusRingType = .none
            target = self
            action = #selector(invoke)
            setAccessibilityIdentifier(["ThemeToggleButton","MinimizeButton","CloseButton"][command.rawValue])
        }
        required init?(coder:NSCoder) {nil}
        override var mouseDownCanMoveWindow:Bool {false}
        override func acceptsFirstMouse(for event:NSEvent?)->Bool {true}
        @objc private func invoke() {
            switch command {
            case .theme:toggleTheme?()
            case .minimize:
                if let window = window as? WorkbenchWindow {window.minimizeFromChrome()}
                else {window?.miniaturize(nil)}
            case .close:window?.performClose(self)
            }
        }
        private var ink:NSColor {
            dark ? NSColor(white:0.957,alpha:1) : NSColor(srgbRed:0.125,green:0.169,blue:0.227,alpha:1)
        }
        func update(dark:Bool,motion:Bool) {
            self.dark = dark
            self.motion = motion
            toolTip = NativeText.localized([dark ? "切换到浅色主题":"切换到深色主题","最小化窗口","关闭窗口"][command.rawValue])
            setAccessibilityLabel(toolTip)
            hoverLayer.backgroundColor = ink.cgColor
            needsDisplay = true
        }
        override func updateTrackingAreas() {
            super.updateTrackingAreas()
            if let area {removeTrackingArea(area)}
            let tracking = NSTrackingArea(rect:bounds,options:[.activeAlways,.mouseEnteredAndExited,.inVisibleRect],owner:self)
            addTrackingArea(tracking)
            area = tracking
        }
        private func hover(_ active:Bool) {
            CATransaction.begin()
            CATransaction.setAnimationDuration(motion ? 0.13:0)
            hoverLayer.opacity = active ? 0.08:0
            CATransaction.commit()
        }
        override func mouseEntered(with event:NSEvent) {hover(true)}
        override func mouseExited(with event:NSEvent) {hover(false)}
        override func draw(_ dirtyRect:NSRect) {
            let p = NSBezierPath()
            p.lineCapStyle = .round
            p.lineJoinStyle = .round
            p.lineWidth = 1.5
            let mid = NSPoint(x:bounds.midX,y:bounds.midY)
            func line(_ x:CGFloat,_ y:CGFloat,_ w:CGFloat,_ h:CGFloat) {
                p.move(to:.init(x:mid.x+x,y:mid.y+y))
                p.line(to:.init(x:mid.x+w,y:mid.y+h))
            }
            switch command {
            case .close:
                line(-6.5,-6.5,6.5,6.5)
                line(-6.5,6.5,6.5,-6.5)
            case .minimize:
                p.lineCapStyle = .butt
                line(-7,0,7,0)
            case .theme where dark:
                p.appendOval(in:NSRect(x:mid.x-3,y:mid.y-3,width:6,height:6))
                for index in 0..<8 {
                    let angle = CGFloat(index) * .pi/4
                    line(6*cos(angle),6*sin(angle),7.5*cos(angle),7.5*sin(angle))
                }
            case .theme:
                let direction:CGFloat = isFlipped ? -1:1
                func position(_ x:CGFloat,_ y:CGFloat)->NSPoint {.init(x:mid.x+x,y:mid.y+direction*y)}
                p.move(to:position(-1.1,7.5))
                p.curve(to:position(7.5,-1.1),controlPoint1:position(-11.5,5.9),controlPoint2:position(-5.9,-11.5))
                p.curve(to:position(-1.1,7.5),controlPoint1:position(2,-2.6),controlPoint2:position(-2.6,2))
            }
            if isHighlighted {
                let t = NSAffineTransform()
                t.translateX(by:mid.x,yBy:mid.y)
                t.scale(by:motion ? 0.94:1)
                t.translateX(by:-mid.x,yBy:-mid.y)
                p.transform(using:t as AffineTransform)
            }
            ink.withAlphaComponent(isHighlighted ? 0.8:1).setStroke()
            p.stroke()
        }
    }
    final class Bar:NSView {
        let buttons = Control.Command.allCases.map(Control.init)
        override init(frame:NSRect) {
            super.init(frame:frame)
            for button in buttons {addSubview(button)}
        }
        required init?(coder:NSCoder) {nil}
        override var mouseDownCanMoveWindow:Bool {true}
    }
    func makeNSView(context:Context)->Bar {Bar(frame:.init(x:0,y:0,width:128,height:48))}
    func updateNSView(_ bar:Bar,context:Context) {
        for control in bar.buttons {
            control.update(dark:dark,motion:motion)
            control.toggleTheme = toggleTheme
        }
    }
}
