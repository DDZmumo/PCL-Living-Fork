// SPDX-License-Identifier: MPL-2.0
import Foundation
#if canImport(FoundationXML)
import FoundationXML
#endif

// Mojang's log4j configuration emits a sequence of XML fragments rather
// than a document. Only buffer a single bounded Event. Loader/native stderr
// remains plain text, including an incomplete fragment when the JVM exits.
struct Log4jEvents {
    private var pending:[String] = []
    private var bytes = 0
    private let time:DateFormatter = {
        let value = DateFormatter()
        value.locale = Locale(identifier:"en_US_POSIX")
        value.dateFormat = "HH:mm:ss"
        return value
    }()

    mutating func finish() -> [String] {
        defer {pending = []; bytes = 0}
        return pending
    }

    mutating func accept(_ line:String) -> [String] {
        let trimmed = line.trimmingCharacters(in:.whitespaces)
        var preceding = [String]()
        if trimmed.hasPrefix("<log4j:Event ") {
            if !pending.isEmpty {preceding = finish()}
        } else if pending.isEmpty {return line.isEmpty ? []:[line]}
        bytes += line.utf8.count+1
        if bytes > 128*1024 || pending.count >= 512 {return preceding + finish() + [line]}
        pending.append(line)
        guard trimmed.hasSuffix("</log4j:Event>") else {return preceding}
        let source = finish()
        let decoded = EventReader()
        let parser = XMLParser(data:Data(source.joined(separator:"\n").utf8))
        parser.shouldResolveExternalEntities = false
        parser.externalEntityResolvingPolicy = .never
        parser.delegate = decoded
        guard parser.parse(),let ms = Int64(decoded.fields["timestamp"] ?? ""),
              (0...253402300799999).contains(ms),
              let level = decoded.fields["level"],let thread = decoded.fields["thread"],
              let logger = decoded.fields["logger"],decoded.hasMessage,
              [thread,logger,level].allSatisfy({!$0.isEmpty && $0.utf8.count <= 1024 &&
                  $0.rangeOfCharacter(from:.controlCharacters) == nil}) else {return preceding + source}
        let stamp = time.string(from:Date(timeIntervalSince1970:Double(ms)/1000))
        let message = "[\(stamp)] [\(thread)/\(level)] [\(logger)]: " + decoded.message
        let lines = (message+"\n"+decoded.trace).split(separator:"\n").map(String.init)
        return preceding + lines
    }

    private final class EventReader:NSObject,XMLParserDelegate {
        var fields:[String:String] = [:]
        var hasMessage = false
        var message = "", trace = ""
        private var current:String?
        func parser(_ parser:XMLParser,didStartElement element:String,namespaceURI:String?,
                    qualifiedName:String?,attributes attributesDict:[String:String] = [:]) {
            switch element {
            case "log4j:Event":fields = attributesDict
            case "log4j:Message":hasMessage = true; current = element
            case "log4j:Throwable":current = element
            default:break
            }
        }
        func parser(_ parser:XMLParser,didEndElement element:String,namespaceURI:String?,qualifiedName:String?) {
            if current == element {current = nil}
        }
        func parser(_ parser:XMLParser,foundCharacters text:String) {
            if current == "log4j:Message" {message += text}
            if current == "log4j:Throwable" {trace += text}
        }
        func parser(_ parser:XMLParser,foundCDATA data:Data) {
            self.parser(parser,foundCharacters:String(decoding:data,as:UTF8.self))
        }
    }
}
