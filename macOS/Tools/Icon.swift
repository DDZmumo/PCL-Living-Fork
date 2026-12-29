import AppKit

let original = NSImage(contentsOfFile: CommandLine.arguments[1])!
let folder = URL(fileURLWithPath: CommandLine.arguments[2])
try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
for points in [16,32,128,256,512] {
    for scale in [1,2] {
        let size = points * scale
        let bitmap = NSBitmapImageRep(bitmapDataPlanes:nil,pixelsWide:size,pixelsHigh:size,bitsPerSample:8,
                                      samplesPerPixel:4,hasAlpha:true,isPlanar:false,colorSpaceName:.deviceRGB,bytesPerRow:0,bitsPerPixel:0)!
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep:bitmap)
        let w = CGFloat(size)
        let shape = NSBezierPath(roundedRect:NSRect(x:w*0.08,y:w*0.08,width:w*0.84,height:w*0.84),xRadius:w*0.19,yRadius:w*0.19)
        NSGradient(starting:NSColor(srgbRed:0.21,green:0.48,blue:0.95,alpha:1),
                   ending:NSColor(srgbRed:0.07,green:0.12,blue:0.34,alpha:1))!.draw(in:shape,angle:-68)
        let rect = NSRect(x:w*0.23,y:w*0.23,width:w*0.54,height:w*0.54)
        let logo = NSImage(size:rect.size,flipped:false) { box in
            original.draw(in:box)
            NSColor.white.setFill()
            box.fill(using:.sourceAtop)
            return true
        }
        logo.draw(in:rect)
        NSGraphicsContext.restoreGraphicsState()
        let suffix = scale == 2 ? "@2x" : ""
        try bitmap.representation(using:.png,properties:[:])!.write(to:folder.appendingPathComponent("icon_\(points)x\(points)\(suffix).png"))
    }
}
