// SPDX-License-Identifier: MPL-2.0
import SwiftUI

@MainActor enum ColorPickerChecks {
    static func run() throws {
        let start = SelectionTone(hue:120,saturation:1,brightness:1)
        try WorkbenchTests.require(start.hex == "#00FF00" && SelectionTone(hue:360,saturation:1,brightness:1).hex == "#FF0000","色相端点")
        try WorkbenchTests.require(start.moved(.left,onHue:true,large:false).hue == 119 &&
                                   start.moved(.up,onHue:true,large:true).hue == 135,"色相步进 1 或 15")
        let size = CGSize(width:300,height:156)
        let point = start.picking(CGPoint(x:75,y:117),in:size,onHue:false)
        try WorkbenchTests.require(point.saturation == 0.25 && point.brightness == 0.25,"饱和度和明度平面")
        try WorkbenchTests.require(start.picking(CGPoint(x:500,y:0),in:size,onHue:true).hue == 360 &&
                                   start.picking(CGPoint(x:-100,y:0),in:size,onHue:true).hue == 0,"拖动色相边界")
        try WorkbenchTests.require(start.applying(" #237aEA ")?.hex == "#237AEA" &&
                                   start.applying("777777")?.hue == 120 && start.applying("#z12345") == nil,"十六进制与灰阶色相")
        var prefs = Preferences()
        let original = try JSONEncoder().encode(prefs)
        let old = try JSONDecoder().decode(Preferences.self,from:original)
        try WorkbenchTests.require(old.selectionTone == nil,"旧设置默认跟随主题")
        prefs.selectionTone = point
        let saved = try JSONDecoder().decode(Preferences.self,from:JSONEncoder().encode(prefs))
        try WorkbenchTests.require(saved.selectionTone == point,"选中颜色保存与读取")
        var style = WorkbenchStyle(dark:true,glass:true,motion:false,strength:0.86)
        let baseline = style.selection
        style.selectionTone = start
        try WorkbenchTests.require(style.selection != baseline,"自定义色应用到选中背景")
        style.selectionTone = nil
        try WorkbenchTests.require(style.selection == baseline,"重置还原选中背景")
        print("PASS HSV plane, hue keyboard steps and bounds, hex input, preference round trip and theme reset")
    }
}
