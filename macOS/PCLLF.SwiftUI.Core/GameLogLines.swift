// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

// Same presentation categories and continuation rules as LaunchLogLines.cs.
// The only input is the launcher's bounded, already redacted display buffer.
enum GameLogKind:String, CaseIterable {
    case info = "信息", warning = "警告", error = "错误", debug = "调试", launcher = "启动器"
    static func toggling(_ kind:Self, in selected:Set<Self>) -> Set<Self> {
        // The empty set denotes the "all" chip.
        var next = selected
        if !next.insert(kind).inserted {next.remove(kind)}
        return next.count == allCases.count ? []:next
    }
    func color(_ dark:Bool) -> NSColor {
        switch self {
        case .info: return .logColor(dark ? 0x6fcf8a:0x15663a)
        case .warning: return .logColor(dark ? 0xf2c36b:0x804b0a)
        case .error: return .logColor(dark ? 0xff7b72:0xa52a30)
        case .debug: return .logColor(dark ? 0xb8b8b8:0x444952)
        case .launcher: return .logColor(dark ? 0x8ab4f8:0x1a4fc2)
        }
    }
}

extension NSColor {
    static func logColor(_ rgb:Int) -> NSColor {
        NSColor(srgbRed:CGFloat(rgb>>16)/255,green:CGFloat((rgb>>8)&255)/255,
                blue:CGFloat(rgb&255)/255,alpha:1)
    }
}

struct GameLogLine {
    enum Tone {case time, thread, source, level, stack}
    let id:Int
    let text:String
    let kind:GameLogKind
    let prefix:Int
    let spans:[(NSRange,Tone)]

    func styled(dark:Bool,wrap:Bool) -> NSAttributedString {
        let font = NSFont.monospacedSystemFont(ofSize:12.5,weight:.regular)
        let style = NSMutableParagraphStyle()
        style.lineSpacing = 2
        style.paragraphSpacing = 3
        if wrap {
            let width = (text as NSString).substring(to:prefix).size(withAttributes:[.font:font]).width
            style.headIndent = min(320,width)
            style.lineBreakMode = .byCharWrapping
        }
        let ink:NSColor
        switch kind {
        case .info: ink = .logColor(dark ? 0xf4f4f4:0x242424)
        case .warning: ink = .logColor(dark ? 0xf0d29a:0x824c09)
        case .error: ink = .logColor(dark ? 0xff9c95:0xa82a30)
        case .debug,.launcher: ink = kind.color(dark)
        }
        let result = NSMutableAttributedString(string:text+"\n",attributes:[.font:font,.foregroundColor:ink,.paragraphStyle:style])
        for (range,tone) in spans {
            let color:NSColor
            switch tone {
            case .time:color = GameLogKind.debug.color(dark).withAlphaComponent(0.9)
            case .thread:color = .logColor(dark ? 0x7db8d8:0x185b78)
            case .source:color = .logColor(dark ? 0xb9a2f0:0x6838a8)
            case .stack:color = .logColor(dark ? 0xe08f89:0x983b37)
            case .level:
                color = kind.color(dark)
                result.addAttribute(.font,value:NSFont.monospacedSystemFont(ofSize:12.5,weight:.semibold),range:range)
            }
            result.addAttribute(.foregroundColor,value:color,range:range)
        }
        return result
    }
}

struct GameLogParser {
    private static let game = try! NSRegularExpression(pattern:#"^(\[\d{1,2}:\d{2}:\d{2}(?:[.,]\d{1,3})?\])\s*(\[[^\]]*?/([A-Z]{3,7})\])(\s*(?:\[[^\]]*\]|\([^\)]*\)))?(?:\s*:)? *"#)
    private static let old = try! NSRegularExpression(pattern:#"^(\d{4}-\d{2}-\d{2} \d{1,2}:\d{2}:\d{2})\s+(\[([A-Z]{3,7})\])(\s*\[[^\]]*\])?(?:\s*:)? *"#)
    private static let launcher = try! NSRegularExpression(pattern:#"^(\[\d{1,2}:\d{2}:\d{2}\])\s+"#)
    private static let stack = try! NSRegularExpression(pattern:#"^(?:\s+at\s|\s*\.\.\.\s\d+\s(?:more|common frames omitted)|\s*Caused by:|\s*Suppressed:|Exception in thread\s|(?:[A-Za-z_$][\w$]*\.)+[A-Z][\w$]*(?:Exception|Error|Throwable)(?::|$))"#)
    private var previous = GameLogKind.info
    private var serial = 0
    mutating func parse(_ text:String) -> GameLogLine {
        serial += 1
        let all = NSRange(location:0,length:text.utf16.count)
        if let m = Self.game.firstMatch(in:text,range:all) ?? Self.old.firstMatch(in:text,range:all) {
            switch (text as NSString).substring(with:m.range(at:3)) {
            case "WARN","WARNING":previous = .warning
            case "ERROR","FATAL","SEVERE":previous = .error
            case "DEBUG","TRACE","FINE","FINER","FINEST":previous = .debug
            default:previous = .info
            }
            var spans:[(NSRange,GameLogLine.Tone)] = [(m.range(at:1),.time),(m.range(at:2),.thread),(m.range(at:3),.level)]
            if m.range(at:4).location != NSNotFound {spans.append((m.range(at:4),.source))}
            return .init(id:serial,text:text,kind:previous,prefix:m.range.length,spans:spans)
        }
        if let m = Self.launcher.firstMatch(in:text,range:all) {
            return .init(id:serial,text:text,kind:.launcher,prefix:m.range.length,spans:[(m.range(at:1),.time)])
        }
        if ["［","[PCL","正在启动 ","启动失败","启动已取消","Minecraft 启动成功","Minecraft 日志监控已结束","游戏退出"].contains(where:text.hasPrefix) {
            return .init(id:serial,text:text,kind:.launcher,prefix:0,spans:[])
        }
        let trace = Self.stack.firstMatch(in:text,range:all) != nil
        if trace && (previous == .info || previous == .debug) {previous = .error}
        return .init(id:serial,text:text,kind:previous,prefix:0,spans:trace ? [(all,.stack)]:[])
    }

    // Preserve already parsed spans and line IDs as the bounded source drops its
    // oldest lines. A new run uses a new parser.
    private(set) var lines:[GameLogLine] = []
    private var raw:[String] = []
    mutating func read(_ next:[String]) {
        if raw == next {return}
        var keep = 0
        if next.starts(with:raw) {keep = raw.count}
        else if let head = next.first {
            if let i = raw.firstIndex(of:head),next.starts(with:raw[i...]) {keep = raw.count-i}
        }
        if keep == 0 {previous = .info}
        lines.removeFirst(lines.count-keep)
        for text in next.dropFirst(keep) {
            let row = parse(text)
            lines.append(row)
        }
        raw = next
    }
}

// NSTextView handles native selection and Cmd+C. Keep its text storage intact
// between batches: only an explicit filter/theme/wrapping change needs a rebuild.
struct GameLogText:NSViewRepresentable {
    let lines:[GameLogLine]
    let dark,wrap,follow:Bool

    final class Console:NSScrollView {
        let editor = NSTextView(usingTextLayoutManager:false)
        private var shown:[GameLogLine] = []
        private var wrapping:Bool?
        private var night:Bool?
        private var autoFollow = false
        override init(frame:NSRect) {
            super.init(frame:frame)
            drawsBackground = false
            hasVerticalScroller = true
            autohidesScrollers = true
            borderType = .noBorder
            editor.isEditable = false
            editor.isSelectable = true
            editor.drawsBackground = false
            editor.allowsUndo = false
            editor.isVerticallyResizable = true
            editor.maxSize = NSSize(width:CGFloat.greatestFiniteMagnitude,height:CGFloat.greatestFiniteMagnitude)
            editor.textContainerInset = .init(width:7,height:7)
            editor.setAccessibilityLabel(NativeText.localized("游戏日志内容"))
            documentView = editor
        }
        required init?(coder:NSCoder) {nil}

        func update(_ input:GameLogText) {
            editor.setAccessibilityLabel(NativeText.localized("游戏日志内容"))
            let redraw = input.wrap != wrapping || input.dark != night
            let enabled = !autoFollow && input.follow
            autoFollow = input.follow
            let first = input.lines.first?.id
            // A filter change can keep the first and last rows, even the
            // same number of rows, while swapping the kinds in between.
            if !redraw && !enabled && shown.elementsEqual(input.lines,by:{$0.id == $1.id}) {return}
            let atEnd = contentView.bounds.maxY >= editor.bounds.height-5
            let selection = editor.selectedRange()
            let anchor = contentView.bounds.origin
            guard let storage = editor.textStorage else {return}
            if input.wrap != wrapping {
                hasHorizontalScroller = !input.wrap
                editor.isHorizontallyResizable = !input.wrap
                editor.autoresizingMask = input.wrap ? [.width]:[]
                editor.minSize = .init(width:contentSize.width,height:contentSize.height)
                editor.setFrameSize(editor.minSize)
                editor.textContainer?.widthTracksTextView = input.wrap
                editor.textContainer?.containerSize = .init(width:input.wrap ? max(1,contentSize.width-14):1_000_000,height:CGFloat.greatestFiniteMagnitude)
            }
            // Keep a retained suffix when the bounded input was trimmed.
            var keep = 0
            if !redraw,let first,let i = shown.firstIndex(where:{$0.id == first}) {
                let suffix = shown[i...]
                if suffix.count <= input.lines.count && input.lines.starts(with:suffix,by:{$0.id == $1.id}) {keep = suffix.count}
            }
            let lost = shown.prefix(shown.count-keep).reduce(0){$0 + $1.text.utf16.count + 1}
            var lostHeight:CGFloat = 0
            if lost > 0,keep > 0,let layout = editor.layoutManager {
                lostHeight = layout.lineFragmentRect(forGlyphAt:layout.glyphIndexForCharacter(at:lost),effectiveRange:nil).minY
            }
            storage.beginEditing()
            if lost > 0 {storage.deleteCharacters(in:.init(location:0,length:lost))}
            for row in input.lines.dropFirst(keep) {storage.append(row.styled(dark:input.dark,wrap:input.wrap))}
            storage.endEditing()
            if selection.length > 0 && keep > 0 && selection.location >= lost && NSMaxRange(selection)-lost <= storage.length {
                editor.setSelectedRange(.init(location:selection.location-lost,length:selection.length))
            } else if lost > 0 {editor.setSelectedRange(.init(location:0,length:0))}
            shown = input.lines
            wrapping = input.wrap
            night = input.dark
            if let container = editor.textContainer {editor.layoutManager?.ensureLayout(for:container)}
            let follow = input.follow && (enabled || keep == 0 || (atEnd && selection.length == 0))
            contentView.scroll(to:NSPoint(x:input.wrap ? 0:anchor.x,y:follow ? max(0,editor.bounds.height-contentSize.height):max(0,anchor.y-lostHeight)))
            reflectScrolledClipView(contentView)
        }
    }
    func makeNSView(context:Context)->Console {Console(frame:.init(x:0,y:0,width:600,height:300))}
    func updateNSView(_ view:Console,context:Context) {view.update(self)}
}
