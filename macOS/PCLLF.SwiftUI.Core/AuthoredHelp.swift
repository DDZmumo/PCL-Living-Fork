// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit
import UniformTypeIdentifiers
import Darwin

// Parse a small tree of data, never instantiate runtime types from a file.
struct HelpElement:Identifiable {
    enum Kind:String {
        case stack = "StackPanel", card = "MyCard", label = "TextBlock", input = "MyTextBox"
        case hint = "MyHint", copy = "CopyText", separator = "Separator"
        var attributes:Set<String> {
            switch self {
            case .stack:return ["Orientation"]
            case .card:return ["Title","CanSwap","IsSwapped","UseAnimation"]
            case .label:return ["Text"]
            case .input:return ["HintText","Text","IsReadOnly"]
            case .hint:return ["Text","IsWarn"]
            case .copy:return ["Text","Title"]
            case .separator:return []
            }
        }
    }
    let id = UUID()
    let kind:Kind
    let attributes:[String:String]
    var text = ""
    var children:[HelpElement] = []
    func flag(_ name:String,default fallback:Bool = false)->Bool {
        attributes[name].map{$0.lowercased() == "true"} ?? fallback
    }
}

final class HelpXML:NSObject,XMLParserDelegate {
    private static let limit = 256*1024
    private var stack:[HelpElement] = []
    private var count = 0
    private var root:HelpElement?
    private var problem:String?

    static func read(_ file:URL) throws -> HelpElement {
        guard file.isFileURL else {throw WorkbenchError("仅支持本地文件。")}
        let fd = Darwin.open(file.path,O_RDONLY|O_NONBLOCK|O_NOFOLLOW|O_CLOEXEC)
        guard fd >= 0 else {throw WorkbenchError("无法打开本地帮助文件。")}
        let handle = FileHandle(fileDescriptor:fd,closeOnDealloc:true)
        defer {try? handle.close()}
        var st = stat()
        guard fstat(fd,&st) == 0,(st.st_mode & S_IFMT) == S_IFREG, st.st_size <= limit,
              let data = try handle.read(upToCount:limit+1) else {throw WorkbenchError("请选择不超过 256 KB 的普通文件。")}
        return try decode(data)
    }

    static func decode(_ data:Data) throws -> HelpElement {
        guard data.count <= limit, !data.contains(0), var xml = String(data:data,encoding:.utf8) else {
            throw WorkbenchError("仅支持不超过 256 KB 的 UTF-8 文本。")
        }
        if xml.first == "\u{feff}" {xml.removeFirst()}
        // Strip only a plain UTF-8 XML declaration. Do not pass encoding
        // overrides, DTDs, entities or processing instructions to the parser.
        if let prolog = xml.range(of:#"^<\?xml\s+version=["']1\.0["'](?:\s+encoding=["'](?:UTF-8|utf-8)["'])?\s*\?>"#,options:.regularExpression) {
            xml.removeSubrange(prolog)
        }
        guard !xml.contains("<!"),!xml.contains("<?") else {
            throw WorkbenchError("帮助卡片不接受文档类型、实体声明、注释或处理指令。")
        }
        let reader = HelpXML()
        let parser = XMLParser(data:Data(xml.utf8))
        parser.shouldResolveExternalEntities = false
        parser.externalEntityResolvingPolicy = .never
        parser.delegate = reader
        guard parser.parse(),reader.problem == nil,reader.stack.isEmpty,let root = reader.root else {
            throw WorkbenchError(reader.problem ?? "帮助卡片 XML 格式有误，请检查第 \(parser.lineNumber) 行。")
        }
        return root
    }
    private func fail(_ parser:XMLParser,_ message:String) {
        problem = "第 \(parser.lineNumber) 行 · "+message
        parser.abortParsing()
    }
    func parser(_ parser:XMLParser,didStartElement name:String,namespaceURI:String?,qualifiedName:String?,
                attributes attrs:[String:String]) {
        count += 1
        guard count <= 256,stack.count < 12 else {return fail(parser,"仅支持最多 256 项和 12 层嵌套。")}
        let tag = name.hasPrefix("local:") ? String(name.dropFirst(6)):name
        let alias = ["LauncherMarkupCard":"MyCard","LauncherMarkupTextBox":"MyTextBox"]
        guard let kind = HelpElement.Kind(rawValue:alias[tag] ?? tag) else {return fail(parser,"包含不支持的元素。")}
        if let parent = stack.last, parent.kind != .stack && parent.kind != .card {return fail(parser,"此控件不能嵌套子项。")}
        for (key,value) in attrs {
            if key == "xmlns" && value == "http://schemas.microsoft.com/winfx/2006/xaml/presentation" {continue}
            if key == "xmlns:local" && value == "clr-namespace:PCL" {continue}
            guard kind.attributes.contains(key),!value.trimmingCharacters(in:.whitespacesAndNewlines).hasPrefix("{") else {
                return fail(parser,"不支持此属性、标记扩展或事件。")
            }
            if ["CanSwap","IsSwapped","UseAnimation","IsReadOnly","IsWarn"].contains(key),
               !["true","false"].contains(value.lowercased()) {return fail(parser,"布尔值需为 True 或 False。")}
            if key == "Orientation" && !["Horizontal","Vertical"].contains(value) {return fail(parser,"未知布局方向。")}
        }
        stack.append(HelpElement(kind:kind,attributes:attrs))
    }
    func parser(_ parser:XMLParser,foundCharacters string:String) {
        if !stack.isEmpty {stack[stack.count-1].text += string}
    }
    func parser(_ parser:XMLParser,didEndElement name:String,namespaceURI:String?,qualifiedName:String?) {
        guard var node = stack.popLast() else {return fail(parser,"元素未配对。")}
        node.text = node.text.trimmingCharacters(in:.whitespacesAndNewlines)
        if !node.text.isEmpty && (!node.kind.attributes.contains("Text") || node.attributes["Text"] != nil) {
            return fail(parser,"请将正文放进单独的 TextBlock。")
        }
        node.text = node.attributes["Text"] ?? node.text
        if stack.isEmpty {root = node} else {stack[stack.count-1].children.append(node)}
    }
}

struct AuthoredHelp:View {
    @EnvironmentObject private var store:WorkbenchStore
    @State private var document:HelpElement?
    @State private var values:[UUID:String] = [:]
    var body:some View {
        Surface(title:"本地帮助卡片") {
            Text("只读查看本地 XML 或 XAML 中的静态卡片。输入仅在此页保留。")
                .font(.callout).fixedSize(horizontal:false,vertical:true)
            HStack {
                Action(title:"打开文件…",symbol:"folder"){choose()}.disabled(store.preview)
                if document != nil {Action(title:"关闭卡片"){document=nil;values.removeAll()}}
            }
            if let document {HelpElementView(node:document,values:$values).id(document.id)}
        }
    }
    private func choose() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.xml]+[UTType(filenameExtension:"xaml")].compactMap{$0}
        guard panel.runModal() == .OK,let url = panel.url else {return}
        do {document = try HelpXML.read(url);values.removeAll()}
        catch {store.failure = Message(text:error.localizedDescription)}
    }
}

private struct HelpElementView:View {
    @Environment(\.workbench) private var style
    let node:HelpElement
    @Binding var values:[UUID:String]
    @State private var toggled = false
    private var children:some View {
        ForEach(node.children) {child in HelpElementView(node:child,values:$values)}
    }
    @ViewBuilder var body:some View {
        switch node.kind {
        case .card:
            let title = node.attributes["Title"] ?? ""
            let fold = node.flag("CanSwap")
            let open = !fold || node.flag("IsSwapped") == toggled
            VStack(alignment:.leading,spacing:10) {
                if fold {
                    Button {
                        withAnimation(node.flag("UseAnimation",default:true) ? style.spring:nil){toggled.toggle()}
                    } label:{
                        HStack {
                            Text(verbatim:title.isEmpty ? NativeText.localized("帮助内容"):title)
                            Spacer()
                            Image(systemName:"chevron.down").rotationEffect(.degrees(open ? 180:0))
                        }.contentShape(Rectangle())
                    }.buttonStyle(Feedback()).accessibilityValue(open ? "已展开":"已折叠")
                } else if !title.isEmpty {Text(verbatim:title).fontWeight(.semibold)}
                if open {children}
            }.frame(maxWidth:.infinity,alignment:.leading).padding(12).frosted()
        case .stack:
            if node.attributes["Orientation"] == "Horizontal" {HStack(spacing:8){children}}
            else {VStack(alignment:.leading,spacing:8){children}}
        case .separator:Divider()
        case .label:Text(verbatim:node.text).textSelection(.enabled).fixedSize(horizontal:false,vertical:true)
        case .hint:
            Label {Text(verbatim:node.text).textSelection(.enabled)} icon:{
                Image(systemName:node.flag("IsWarn") ? "exclamationmark.triangle":"info.circle")
            }.font(.callout)
        case .copy:
            Action(title:node.attributes["Title"] ?? "复制文本",symbol:"doc.on.doc"){copyText(node.text)}
                .disabled(node.text.isEmpty)
        case .input:
            let prompt = node.attributes["HintText"] ?? ""
            if node.flag("IsReadOnly") {Text(verbatim:node.text.isEmpty ? prompt:node.text).textSelection(.enabled)}
            else {
                TextField(prompt,text:Binding(get:{values[node.id] ?? node.text},set:{values[node.id]=$0})).glassInput()
            }
        }
    }
}
