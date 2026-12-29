// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

struct DocumentImage:View {
    @EnvironmentObject private var store:WorkbenchStore
    let url:URL
    let caption:String
    @State private var requested=false
    @State private var image:NSImage?
    @State private var message:String?
    struct Payload:Decodable {let bytes:Data}

    nonisolated static func decode(_ bytes:Data)throws ->CGImage {
        guard bytes.count<=6*1024*1024,let frame=CustomInstanceIcon.thumbnail(bytes,maximum:1600) else {
            throw WorkbenchError("无法解码这张图片。")
        }
        return frame
    }

    var body:some View {
        VStack(alignment:.leading,spacing:6) {
            if let image {
                Image(nsImage:image).resizable().scaledToFit().frame(maxHeight:440)
                    .clipShape(RoundedRectangle(cornerRadius:8))
                    .accessibilityLabel(Text(verbatim:caption.isEmpty ? url.host ?? "":caption))
            } else if requested {
                HStack {
                    ProgressView().controlSize(.small)
                    Action(title:"取消"){requested=false}
                }
            } else {
                Action(title:"显示图片",symbol:"photo"){requested=true}.disabled(store.preview)
            }
            HStack {
                Text(verbatim:url.host ?? "").lineLimit(1).truncationMode(.middle)
                Link("在浏览器中打开",destination:url)
            }.font(.callout).help(url.absoluteString)
            if let message {Text(NativeText.message(message)).font(.callout).foregroundStyle(.secondary)}
        }
        .task(id:requested) {
            guard requested,!store.preview,image==nil else {return}
            message=nil
            do {
                let input:Parameters=["root":store.storage.directory.path,"action":"image","url":url.absoluteString,"approved":true]
                let payload:Payload=try await Core.call(.homepage,input)
                let frame=try await Task.detached(priority:.utility){try Self.decode(payload.bytes)}.value
                try Task.checkCancellation()
                image=NSImage(cgImage:frame,size:NSSize(width:frame.width,height:frame.height))
            } catch where Task.isCancelled {return}
            catch {message=error.localizedDescription;requested=false}
        }
    }
}
