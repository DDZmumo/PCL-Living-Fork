// SPDX-License-Identifier: MPL-2.0
// The Finder window itself supplies the two icons, names and alias badge.
// Provide only the continuous neutral background and the dashed drag arrow.
import AppKit

let params=CommandLine.arguments
if params.count==4,params[1]=="verify" {
    // Finder stores a legacy AliasRecord inside icvp. Conversion is solely
    // for checking the alias after UDZO conversion and read-only remount.
    let bytes=try Data(contentsOf:URL(fileURLWithPath:params[2]))
    guard let bookmark=CFURLCreateBookmarkDataFromAliasRecord(nil,bytes as CFData)?.takeRetainedValue() else {exit(1)}
    var stale=false
    let url=try URL(resolvingBookmarkData:bookmark as Data,options:[.withoutUI,.withoutMounting],
                    relativeTo:nil,bookmarkDataIsStale:&stale)
    let target=URL(fileURLWithPath:params[3]).resolvingSymlinksInPath()
    let reps=NSBitmapImageRep.imageReps(with:try Data(contentsOf:target))
    guard target.path==url.resolvingSymlinksInPath().path else {
        print("Finder resolved the background on a different volume");exit(1)
    }
    guard reps.contains(where:{$0.pixelsWide==608 && $0.pixelsHigh==280}),
          reps.contains(where:{$0.pixelsWide==1216 && $0.pixelsHigh==560}) else {
        print("Expected both 608x280 and 1216x560 Finder background images");exit(1)
    }
    print("Finder background resolves to the mounted volume, 1x + 2x")
    exit(0)
}
guard params.count==2 else {exit(2)}
let logical=CGSize(width:608,height:280)
var layers=[NSBitmapImageRep]()
for scale in [1,2] {
    guard let rep=NSBitmapImageRep(bitmapDataPlanes:nil,pixelsWide:Int(logical.width)*scale,
                                  pixelsHigh:Int(logical.height)*scale,bitsPerSample:8,samplesPerPixel:4,
                                  hasAlpha:true,isPlanar:false,colorSpaceName:.deviceRGB,bytesPerRow:0,bitsPerPixel:0),
          let context=NSGraphicsContext(bitmapImageRep:rep) else {exit(1)}
    let g=context.cgContext
    g.scaleBy(x:CGFloat(scale),y:CGFloat(scale))
    // Flip the y axis to Finder coordinates and center on the icon row.
    g.translateBy(x:0,y:logical.height);g.scaleBy(x:1,y:-1)
    g.setFillColor(CGColor(srgbRed:0.932,green:0.93,blue:0.93,alpha:1))
    g.fill(CGRect(origin:.zero,size:logical))
    g.translateBy(x:logical.width/2,y:138)
    g.setStrokeColor(CGColor(srgbRed:0.38,green:0.38,blue:0.39,alpha:1))
    g.setLineWidth(2.25);g.setLineJoin(.round);g.setLineCap(.round)
    g.setLineDash(phase:1,lengths:[4.6,4.8])
    g.move(to:CGPoint(x:-39,y:-17))
    for p in [CGPoint(x:-9,y:-17),CGPoint(x:-9,y:-45),CGPoint(x:39,y:0),CGPoint(x:-9,y:45),
              CGPoint(x:-9,y:17),CGPoint(x:-39,y:17)] {g.addLine(to:p)}
    g.closePath();g.strokePath()
    rep.size=logical
    layers.append(rep)
}
guard let data=NSBitmapImageRep.tiffRepresentationOfImageReps(in:layers,using:.lzw,factor:1) else {exit(1)}
try data.write(to:URL(fileURLWithPath:CommandLine.arguments[1]),options:.atomic)
