// macOS rendering adapter for the original classic XAML resources. See ../LICENCE.
import AppKit
import SwiftUI

typealias XamlElement = [String:String]
extension Dictionary where Key == String,Value == String {
    var controlName:String {self["Name"] ?? ""}
    var caption:String {self["Text"] ?? self["Title"] ?? self["AutomationProperties.Name"] ?? self["ToolTip"] ?? ""}
    var logo:String {self["Logo"] ?? self["Data"] ?? ""}
    func units(_ key:String,_ fallback:CGFloat = 0) -> CGFloat { CGFloat(Double(self[key] ?? "") ?? Double(fallback)) }
    func inset(_ n:Int) -> CGFloat {
        let values = (self["Margin"] ?? "0").split(separator:",").compactMap{Double($0.trimmingCharacters(in:.whitespaces))}
        return values.isEmpty ? 0 : CGFloat(values[n % values.count])
    }
}

struct ClassicMarkup:Decodable {
    let pages:[String:[XamlElement]]
    let settings:[String:Double]
    let icons:[String:String]
    let logo:String
    let accounts:[String:String]
    let colors:[String:[String:String]]
    let buttons:[String:[String]]
    static let shared:ClassicMarkup = {
        #if PCLLF_TESTS
        let url = URL(fileURLWithPath:CommandLine.arguments[1]).plus("Resources/Classic.json")
        #else
        let url = Bundle.main.resourceURL!.plus("Classic.json")
        #endif
        do { return try JSONDecoder().decode(Self.self,from:Data(contentsOf:url)) }
        catch { fatalError("PCLLF 1.8.3 Classic.json unavailable: \(error)") }
    }()
    func node(_ page:String,_ name:String) -> XamlElement { pages[page]?.first(where:{$0.controlName == name}) ?? [:] }
    func property(_ key:String,_ fallback:CGFloat = 0) -> CGFloat {CGFloat(settings[key] ?? Double(fallback))}
    func title(_ page:String,_ name:String,_ fallback:String = "") -> String {
        let el = node(page,name)
        return (el["Text"] ?? el["Title"] ?? el["HintText"] ?? el["Content"])?.word ?? el.caption.word ?? fallback
    }
    func top(_ name:String) -> XamlElement {node("FormMain",name)}
    func image(_ relative:String) -> NSImage? {
        #if PCLLF_TESTS
        let path = URL(fileURLWithPath:CommandLine.arguments[1]).plus("Resources/Images").plus(relative)
        #else
        guard let path = Bundle.main.resourceURL?.plus("Images").plus(relative) else {return nil}
        #endif
        return NSImage(contentsOf:path)
    }
    var tabs:[XamlElement] { pages["FormMain"]?.filter{$0.controlName.hasPrefix("BtnTitleSelect")} ?? [] }
}
let classic = ClassicMarkup.shared

// WPF StreamGeometry's path grammar includes abbreviated commands and SVG endpoint arcs.
// Keep the original control artwork in vector form even on a high resolution display.
private final class IconPath:NSObject {
    let geometry:CGPath
    let evenOdd:Bool
    static let cache = NSCache<NSString,IconPath>()
    static func read(_ path:String) -> IconPath {
        let key = path as NSString
        if let cached = cache.object(forKey:key) {return cached}
        let glyph = IconPath(path)
        cache.setObject(glyph,forKey:key)
        return glyph
    }
    private init(_ text:String) {
        let source = text.trimmed
        let outline = source.hasPrefix("Outline2 ")
        evenOdd = !source.hasPrefix("F1") && !outline
        var code = source
        if outline {code.removeFirst("Outline2 ".count)}
        if code.hasPrefix("F0") || code.hasPrefix("F1") {code.removeFirst(2)}
        let scan = Scanner(string:code)
        scan.locale = Locale(identifier:"en_US_POSIX")
        scan.charactersToBeSkipped = CharacterSet.whitespacesAndNewlines.union(CharacterSet(charactersIn:","))
        let g = CGMutablePath()
        var current = CGPoint.zero, start = CGPoint.zero, control = CGPoint.zero
        var cmd = "",last = ""
        var limit = 20000
        while !scan.isAtEnd && limit > 0 {
            limit -= 1
            let marker = scan.currentIndex
            if let op = scan.scanCharacters(from:.letters) {
                if op.count > 1 {scan.currentIndex = code.index(scan.currentIndex,offsetBy:1-op.count)}
                cmd = String(op.prefix(1))
            }
            let upper = cmd.uppercased(), rel = cmd != upper
            func n() -> CGFloat {let value = scan.scanDouble() ?? 0;return value.isFinite ? CGFloat(value) : 0 }
            func point() -> CGPoint {CGPoint(x:n()+(rel ? current.x:0),y:n()+(rel ? current.y:0))}
            func reflected() -> CGPoint {CGPoint(x:2*current.x-control.x,y:2*current.y-control.y)}
            switch upper {
            case "M": current = point();g.move(to:current);start = current;cmd = rel ? "l":"L"
            case "L": current = point();g.addLine(to:current)
            case "H": current.x = n()+(rel ? current.x:0);g.addLine(to:current)
            case "V": current.y = n()+(rel ? current.y:0);g.addLine(to:current)
            case "C","S":
                let first = upper == "C" ? point() : (["C","S"].contains(last) ? reflected() : current)
                control = point();let end = point();g.addCurve(to:end,control1:first,control2:control);current = end
            case "Q","T":
                control = upper == "Q" ? point() : (["Q","T"].contains(last) ? reflected() : current)
                let end = point();g.addQuadCurve(to:end,control:control);current = end
            case "A":
                let x = n(), y = n(), degrees = n(), large = n() != 0, forward = n() != 0, end = point()
                Self.arc(g,current,end,x,y,degrees,large,forward)
                current = end
            case "Z": g.closeSubpath();current = start;cmd = ""
            default: limit = 0
            }
            if marker == scan.currentIndex {break}
            last = upper
        }
        geometry = outline ? g.copy(strokingWithWidth:2,lineCap:.round,lineJoin:.round,miterLimit:10):g
    }
    private static func arc(_ p:CGMutablePath,_ a:CGPoint,_ b:CGPoint,_ rx:CGFloat,_ ry:CGFloat,_ deg:CGFloat,_ large:Bool,_ sweep:Bool) {
        var x = abs(rx),y = abs(ry)
        guard x > 0, y > 0, a != b else {p.addLine(to:b);return}
        let phi = deg * .pi / 180, c = cos(phi), s = sin(phi)
        let dx = (a.x-b.x)/2,dy = (a.y-b.y)/2
        let tx = c*dx+s*dy,ty = -s*dx+c*dy
        let resize = sqrt((tx*tx)/(x*x)+(ty*ty)/(y*y))
        if resize > 1 {x *= resize; y *= resize}
        let denom = x*x*ty*ty+y*y*tx*tx
        guard denom > 0 else {p.addLine(to:b);return}
        let factor = (large == sweep ? CGFloat(-1):1)*sqrt(max(0,(x*x*y*y-denom)/denom))
        let ux = factor*x*ty/y, uy = -factor*y*tx/x
        let cx = c*ux-s*uy+(a.x+b.x)/2, cy = s*ux+c*uy+(a.y+b.y)/2
        let angle = atan2((ty-uy)/y,(tx-ux)/x)
        var da = atan2((-ty-uy)/y,(-tx-ux)/x)-angle
        if !sweep && da > 0 { da -= 2 * .pi }
        if sweep && da < 0 { da += 2 * .pi }
        let pieces = max(1,Int(ceil(abs(da)/(.pi/2))))
        let step = da/CGFloat(pieces)
        func at(_ t:CGFloat,_ offset:CGFloat = 0) -> CGPoint {
            let lx = x*(cos(t)-offset*sin(t)), ly = y*(sin(t)+offset*cos(t))
            return CGPoint(x:cx+c*lx-s*ly,y:cy+s*lx+c*ly)
        }
        for i in 0..<pieces {
            let t = angle + CGFloat(i)*step,k = 4*tan(step/4)/3
            p.addCurve(to:i == pieces-1 ? b:at(t+step),control1:at(t,k),control2:at(t+step,-k))
        }
    }
}

struct LFIcon:View {
    private let glyph:IconPath
    let size:CGFloat
    init(_ value:String,_ size:CGFloat = 16) {
        glyph = IconPath.read(classic.icons[value] ?? value)
        self.size = size
    }
    var body:some View {
        let box = glyph.geometry.boundingBoxOfPath
        let scale = size/max(0.01,max(box.width,box.height))
        var matrix = CGAffineTransform(a:scale,b:0,c:0,d:scale,tx:size/2-(box.isNull ? 0:box.midX)*scale,ty:size/2-(box.isNull ? 0:box.midY)*scale)
        return Path(glyph.geometry.copy(using:&matrix) ?? glyph.geometry)
            .fill(style:FillStyle(eoFill:glyph.evenOdd)).frame(width:size,height:size).accessibilityHidden(true)
    }
    static func hasGeometry(_ value:String) -> Bool {
        let b = IconPath.read(classic.icons[value] ?? value).geometry.boundingBoxOfPath
        return !b.isEmpty && b.width.isFinite && b.height.isFinite
    }
}

