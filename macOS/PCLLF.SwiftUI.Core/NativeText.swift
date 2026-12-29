// SPDX-License-Identifier: MPL-2.0
import Foundation

// Only launcher labels are localized. Never translate a JSON key, shortcut,
// filesystem path, account name, game output or server-provided description.
enum NativeText {
    static let changed = Notification.Name("PCLLF.NativeTextChanged")
    static func language(_ choice:String?,preferred:[String] = Locale.preferredLanguages)->String {
        switch choice {
        case "en","en-US":return "en"
        case "zh-Hans","zh-CN":return "zh-Hans"
        default:return preferred.first?.lowercased().hasPrefix("en") == true ? "en":"zh-Hans"
        }
    }
    static func locale(_ choice:String?)->Locale {Locale(identifier:language(choice))}
    private final class Selection:@unchecked Sendable {
        let lock = NSLock()
        var code = NativeText.language(nil)
    }
    private static let choice = Selection()
    static var active:String {choice.lock.withLock{choice.code}}
    @MainActor static func use(_ value:String?) {
        let next = language(value)
        let previous = choice.lock.withLock {
            let old = choice.code
            choice.code = next
            return old
        }
        if previous != next {NotificationCenter.default.post(name:changed,object:nil)}
    }

    private static let english:[String:String] = {
        let path = Package.resources.appendingPathComponent("en.lproj/Native.strings")
        guard let bytes = try? Data(contentsOf:path),
              let result = try? PropertyListDecoder().decode([String:String].self,from:bytes) else {return [:]}
        return result
    }()
    static func localized(_ source:String,language:String? = nil)->String {
        guard (language ?? active) == "en" else {return source}
        return english[source] ?? source
    }

    static func keyBinding(_ display:String)->String {
        guard active == "en" else {return display}
        return display.components(separatedBy:" + ").map {component in
            if component.hasPrefix("小键盘 ") {return "Keypad "+component.dropFirst(4)}
            if component.hasPrefix("鼠标 ") {return "Mouse "+component.dropFirst(3)}
            return localized(component)
        }.joined(separator:" + ")
    }

    private static let field = try! NSRegularExpression(pattern:#"\{([0-9]+)\}"#)
    private static func fill(_ source:String,values:[String])->String {
        let original = source as NSString
        let result = NSMutableString(string:source)
        for match in field.matches(in:source,range:NSRange(location:0,length:original.length)).reversed() {
            guard let index = Int(original.substring(with:match.range(at:1))),values.indices.contains(index) else {continue}
            result.replaceCharacters(in:match.range,with:values[index])
        }
        return result as String
    }
    static func format(_ template:String,_ values:Any...)->String {
        fill(localized(template),values:values.map{String(describing:$0)})
    }

    // Existing Swift and Core operations emit some already formatted status
    // strings. Resolve only complete, anchored templates from the local catalog.
    // Keep substitutions verbatim, including names that happen to be labels.
    private struct Pattern {
        let parts:[String]
        let translation:String
        let fixedLength:Int
        // The intervening text may be a user-controlled version name or path.
        // Scan each separator once. Never backtrack or reinterpret a capture.
        func render(_ source:NSString)->String? {
            let prefix = parts[0], suffix = parts[parts.count-1]
            let begin = prefix.utf16.count, end = source.length-suffix.utf16.count
            guard source.length >= fixedLength+parts.count-1,
                  source.compare(prefix,options:.literal,range:NSRange(location:0,length:begin)) == .orderedSame,
                  source.compare(suffix,options:.literal,range:NSRange(location:end,length:source.length-end)) == .orderedSame
            else {return nil}
            var position = begin
            var values = [String]()
            for index in 1..<parts.count {
                guard position < end else {return nil}
                let next = index == parts.count-1 ? NSRange(location:end,length:0) :
                    source.range(of:parts[index],options:.literal,range:NSRange(location:position,length:end-position))
                guard next.location != NSNotFound,next.location > position else {return nil}
                let value = source.substring(with:NSRange(location:position,length:next.location-position))
                guard value.rangeOfCharacter(from:.newlines) == nil else {return nil}
                values.append(value)
                position = NSMaxRange(next)
            }
            return NativeText.fill(translation,values:values)
        }
    }
    private static let messages:[String:[Pattern]] = {
        var result:[String:[Pattern]] = [:]
        for (source,translation) in english where source.contains("{0}") {
            let text = source as NSString
            let slots = field.matches(in:source,range:NSRange(location:0,length:text.length))
            guard !slots.isEmpty,slots.count <= 5 else {continue}
            var parts = [String]()
            var position = 0
            var supported = true
            for (index,slot) in slots.enumerated() {
                if text.substring(with:slot.range(at:1)) != String(index) || index > 0 && position == slot.range.location {
                    supported = false;break
                }
                parts.append(text.substring(with:NSRange(location:position,length:slot.range.location-position)))
                position = NSMaxRange(slot.range)
            }
            guard supported else {continue}
            parts.append(text.substring(from:position))
            let fixed = text.length-slots.count*3
            guard fixed >= 2 else {continue}
            let key = slots[0].range.location == 0 ? "":String(source.prefix(1))
            result[key,default:[]].append(Pattern(parts:parts,translation:translation,fixedLength:fixed))
        }
        return result.mapValues{$0.sorted{$0.fixedLength > $1.fixedLength}}
    }()
    static func message(_ source:String)->String {
        guard active == "en",!source.isEmpty else {return source}
        if let direct = english[source] {return direct}
        guard source.utf8.count < 2048,source.unicodeScalars.contains(where:{(0x3400...0x9fff).contains($0.value)}) else {return source}
        let line = source as NSString
        for key in [String(source.prefix(1)),""] {
            guard let candidates = messages[key] else {continue}
            for candidate in candidates {
                if let result = candidate.render(line) {return result}
            }
        }
        return source
    }
}
