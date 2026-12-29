// SPDX-License-Identifier: MPL-2.0
import AppKit
let svg = URL(fileURLWithPath:CommandLine.arguments[1])
let target = URL(fileURLWithPath:CommandLine.arguments[2])
guard let icon = NSImage(contentsOf:svg) else { fatalError("无法读取 SVG") }
try FileManager.default.createDirectory(at:target,withIntermediateDirectories:true)
for dimension in [16,32,128,256,512] {
    for scale in 1...2 {
        let size = dimension*scale
        guard let bitmap = NSBitmapImageRep(bitmapDataPlanes:nil,pixelsWide:size,pixelsHigh:size,bitsPerSample:8,samplesPerPixel:4,hasAlpha:true,isPlanar:false,colorSpaceName:.deviceRGB,bytesPerRow:0,bitsPerPixel:0),
              let context = NSGraphicsContext(bitmapImageRep:bitmap) else { fatalError("无法创建图标") }
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = context
        context.imageInterpolation = .high
        icon.draw(in:NSRect(x:0,y:0,width:size,height:size),from:.zero,operation:.copy,fraction:1)
        NSGraphicsContext.restoreGraphicsState()
        let file = "icon_\(dimension)x\(dimension)" + (scale == 2 ? "@2x" : "") + ".png"
        try bitmap.representation(using:.png,properties:[:])!.write(to:target.appendingPathComponent(file))
    }
}


func chunk(_ key:String,_ payload:Data) -> Data {
    var len = UInt32(8+payload.count).bigEndian
    return Data(key.utf8) + withUnsafeBytes(of:&len){Data($0)} + payload
}
let sizes = ["icp4":"16x16","icp5":"32x32","ic07":"128x128","ic08":"256x256","ic09":"512x512",
             "ic10":"512x512@2x","ic11":"16x16@2x","ic12":"32x32@2x","ic13":"128x128@2x","ic14":"256x256@2x"]
var bundle = Data()
for (tag,name) in sizes.sorted(by:{$0.key < $1.key}) {
    let data = try Data(contentsOf:target.appendingPathComponent("icon_" + name + ".png"))
    bundle.append(chunk(tag,data))
}
let file = target.deletingPathExtension().appendingPathExtension("icns")
try chunk("icns",bundle).write(to:file,options:.atomic)
guard let check = NSImage(contentsOf:file),check.size.width >= 512 else { fatalError("图标读取失败") }

