// Classic PageOtherAbout.xaml rendering adapter. Original text, credits and destinations belong to PCL and LF.
import SwiftUI
import AppKit
import UniformTypeIdentifiers

struct AboutPage:View {
    @EnvironmentObject private var desk:Desk
    private struct GroupData:Identifiable {
        let header:XamlElement
        var rows = [XamlElement]()
        var id:String {header.caption}
    }
    private var sections:[GroupData] {
        var groups:[GroupData] = []
        for el in classic.pages["PageOtherAbout"] ?? [] {
            if el["Kind"] == "MyCard" {groups.append(GroupData(header:el))}
            else if !groups.isEmpty {groups[groups.count-1].rows.append(el)}
        }
        return groups
    }
    var body:some View {
        LFScroll {
            ForEach(sections){section in
                if section.header["CanSwap"] == "True" {
                    ClassicGroup(section.header.caption,expanded:section.header["IsSwapped"] != "True"){
                        content(section).padding(.horizontal,15).padding(.bottom,6)
                    }
                } else {LFCard(section.header.caption){content(section)}}
            }
        }
    }
    @ViewBuilder private func content(_ group:GroupData)->some View {
        let list = group.rows.filter{$0["Kind"]=="MyListItem"}
        if !list.isEmpty {
            VStack(alignment:.leading,spacing:0) {
                ForEach(list,id:\.self){row in
                    contributor(row,group.rows)
                    if row.caption=="DDZmumo" {macContributor}
                }
            }
        } else {
            VStack(alignment:.leading,spacing:10) {
                let nodes = group.rows.filter{["MyButton","TextBlock"].contains($0["Kind"]) && !$0.caption.isEmpty && $0["Visibility"] != "Collapsed"}
                ForEach(Array(nodes.enumerated()),id:\.offset){index,node in
                    if node["Kind"]=="MyButton" {
                        if index == 0 || nodes[index-1]["Kind"] != "MyButton" {
                            let buttons = Array(nodes[index...].prefix{$0["Kind"] == "MyButton"})
                            LazyVGrid(columns:[.init(.adaptive(minimum:151),spacing:10)],alignment:.leading,spacing:8){
                                ForEach(buttons,id:\.self){button in control(button)}
                            }
                        }
                    } else {
                        Text(node.caption).lineSpacing(4).textSelection(.enabled).fixedSize(horizontal:false,vertical:true)
                    }
                }
                if group.id == "离线许可与来源" {
                    HStack {
                        ActionButton("查看许可文档"){showNotices()}
                        ActionButton("使用说明"){
                            if let file = Bundle.main.resourceURL?.plus("Guide.txt"),file.exists {NSWorkspace.shared.open(file)}
                        }
                    }
                }
            }
        }
    }
    private var macContributor:some View {
        HStack(spacing:14) {
            // Fit the entire cup, including its handle, inside the avatar.
            // Keep the original JPEG scan untouched and frame it at display time.
            if let cup=classic.image("Heads/Pumivicteap.jpeg") {
                let scale:CGFloat=34/454
                Image(nsImage:cup).resizable().interpolation(.high)
                    .frame(width:1491*scale,height:1085*scale)
                    .offset(x:7.5*scale,y:76.5*scale)
                    .frame(width:34,height:34)
                    .clipShape(RoundedRectangle(cornerRadius:6,style:.continuous))
                    .accessibilityHidden(true)
            }
            VStack(alignment:.leading,spacing:3){
                Text("Pumivicteap").font(.system(size:14)).lineLimit(1)
                Text("macOS适配负责人").foregroundStyle(.secondary).font(.system(size:12))
            }
            Spacer(minLength:2)
        }.frame(minHeight:45)
    }
    private func contributor(_ row:XamlElement,_ rows:[XamlElement])->some View {
        let position = row["Grid.Row"] ?? "0"
        let same = rows.filter{($0["Grid.Row"] ?? "0")==position}
        let image = same.first{$0["Kind"] == "Image"}?["Source"]?.components(separatedBy:"/").last ?? ""
        let path = (image == "LivingPCL-256.png" ? "Branding/":"Heads/")+image
        return HStack(spacing:14) {
            ClassicItemImage(key:path,size:34)
            VStack(alignment:.leading,spacing:3){
                Text(row.caption).font(.system(size:14)).lineLimit(1)
                Text((row["Info"] ?? "").replacingOccurrences(of:"%VERSION%",with:Product.version))
                    .foregroundStyle(.secondary).font(.system(size:12)).lineLimit(2)
            }
            Spacer(minLength:2)
            if let button = same.first(where:{$0["Kind"] == "MyButton"}) {control(button).frame(width:132)}
        }.frame(minHeight:45)
    }
    private func control(_ element:XamlElement)->some View {
        LFButton(emphasize:element["ColorType"] == "Highlight",height:element.units("Height",32),action:{
            if element.controlName == "BtnAboutUpdate" {desk.areaSettings = "ItemUpdate";desk.change(.settings)}
            else if element.caption == "保存对应源码" {saveSources()}
            else if let address = element["CustomEventService.EventData"],address.hasPrefix("https://") {desk.openLink(address)}
            else {showNotices()}
        }) {Text(element.caption).lineLimit(1)}
    }
    private func showNotices(){
        if let dir = Bundle.main.resourceURL?.plus("Notices"),dir.folder {desk.openFolder(dir,create:false)}
        else if let file = Bundle.main.resourceURL?.plus("NOTICE.md") {desk.reveal(file)}
    }
    private func saveSources(){
        guard let source = Bundle.main.resourceURL?.plus("Notices/HMCLTransformerDiscoveryService.zip"),source.exists else {showNotices();return}
        let panel = NSSavePanel()
        panel.nameFieldStringValue = source.leaf;panel.allowedContentTypes = [.zip]
        if panel.runModal() == .OK,let path = panel.url {
            desk.orReport{try Data(contentsOf:source).write(to:path,options:.atomic);desk.reveal(path)}
        }
    }
}
