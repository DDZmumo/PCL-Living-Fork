// SPDX-License-Identifier: MPL-2.0
import Foundation
import ImageIO
import CoreGraphics

/// Public Java skin data only. Never save an access token, the base64
/// properties blob, a profile response, or a third-party image URL.
enum ProfileSkin {
    static func player(_ raw:String) -> String? {
        guard raw.count==32,raw.isHex else {return nil}
        return raw.lowercased()
    }
    static func texture(_ raw:String) -> URL? {
        guard let url=URL(string:raw),["https","http"].contains(url.scheme),
              url.host?.lowercased()=="textures.minecraft.net",url.port==nil,url.user==nil,url.password==nil,
              url.query==nil,url.fragment==nil else {return nil}
        let key=url.lastPathComponent
        guard (32...64).contains(key.count),key.isHex,url.path=="/texture/"+key else {return nil}
        // Session-server properties may still advertise HTTP for this host.
        return URL(string:"https://textures.minecraft.net/texture/"+key.lowercased())
    }
    static func active(_ profile:Object) -> URL? {
        guard let skin=profile.list("skins").first(where:{$0.str("state").uppercased()=="ACTIVE"}) else {return nil}
        return texture(skin.str("url"))
    }
    static func publicTexture(_ profile:Object,for id:String) throws -> URL? {
        guard let uuid=player(id),player(profile.str("id"))==uuid,
              let property=profile.list("properties").first(where:{$0.str("name")=="textures"}),
              let raw=Data(base64Encoded:property.str("value")),raw.count<=128*1024,
              let json=try? parseObject(raw),player(json.str("profileId"))==uuid,json["textures"] is Object
        else {throw Issue("皮肤资料与当前角色不匹配。")}
        let entries=json.obj("textures")
        guard entries["SKIN"] != nil else {return nil}
        guard let result=texture(entries.obj("SKIN").str("url")) else {throw Issue("该角色的皮肤地址无效。")}
        return result
    }
    static func resolve(_ id:String) async throws -> URL? {
        guard let uuid=player(id),let url=URL(string:"https://sessionserver.mojang.com/session/minecraft/profile/"+uuid) else {
            throw Issue("角色 ID 无效。")
        }
        let data=try await TransferReader.shared.read(URLRequest(url:url,timeoutInterval:7),limit:256*1024)
        return try publicTexture(parseObject(data),for:uuid)
    }
    static func fetch(_ url:URL) async throws -> Data {
        guard let trusted=texture(url.absoluteString) else {throw Issue("无法识别皮肤来源。")}
        let bytes=try await TransferReader.shared.read(URLRequest(url:trusted,timeoutInterval:7),limit:1024*1024)
        guard decode(bytes) != nil else {throw Issue("无法读取角色皮肤。")}
        return bytes
    }
    static func cache(_ layout:Layout,_ id:String) -> URL? {
        guard let uuid=player(id) else {return nil}
        return try? layout.cache.confined("java-skins/"+uuid+".png")
    }
    static func cached(_ layout:Layout,_ id:String) -> CGImage? {
        guard let file=cache(layout,id),let length=file.residentSize,length>0,length<=1024*1024,
              let bytes=try? Data(contentsOf:file) else {return nil}
        return decode(bytes)
    }
    static func store(_ data:Data,_ layout:Layout,_ id:String) throws {
        guard let file=cache(layout,id),decode(data) != nil else {throw Issue("皮肤文件无效。")}
        try file.up.makeDir()
        try data.write(to:file,options:.atomic)
    }
    static func clear(_ layout:Layout,_ id:String) {
        guard let file=cache(layout,id),file.residentSize != nil else {return}
        try? fs.removeItem(at:file)
    }
    static func decode(_ data:Data) -> CGImage? {
        guard data.count<=1024*1024,data.starts(with:[137,80,78,71,13,10,26,10]),
              let source=CGImageSourceCreateWithData(data as CFData,nil),CGImageSourceGetCount(source)==1,
              let props=CGImageSourceCopyPropertiesAtIndex(source,0,nil) as? [CFString:Any],
              props[kCGImagePropertyPixelWidth] as? Int==64,
              let height=props[kCGImagePropertyPixelHeight] as? Int,[32,64].contains(height),
              let raw=CGImageSourceCreateImageAtIndex(source,0,nil) else {return nil}
        return face(raw)
    }
    static func face(_ image:CGImage) -> CGImage? {
        guard image.width>=64,image.width<=4096,image.width%64==0,
              image.height==image.width || image.height*2==image.width else {return nil}
        let edge=image.width/8
        let rect=CGRect(x:0,y:0,width:edge,height:edge)
        guard let base=image.cropping(to:rect.offsetBy(dx:CGFloat(edge),dy:CGFloat(edge))),
              let overlay=image.cropping(to:rect.offsetBy(dx:CGFloat(edge*5),dy:CGFloat(edge))),
              let ctx=CGContext(data:nil,width:edge,height:edge,bitsPerComponent:8,bytesPerRow:edge*4,
                                space:CGColorSpaceCreateDeviceRGB(),bitmapInfo:CGImageAlphaInfo.premultipliedLast.rawValue)
        else {return nil}
        ctx.interpolationQuality = .none
        // Legacy opaque textures often put a solid unused block in the hat
        // region. Minecraft clears it when the legacy overlay is wholly opaque.
        if image.height*2==image.width {
            ctx.draw(overlay,in:rect)
            if let pixels=ctx.data?.assumingMemoryBound(to:UInt8.self),
               (0..<(edge*edge)).allSatisfy({pixels[$0*4+3]==255}) {return base}
            ctx.clear(rect)
        }
        ctx.draw(base,in:rect);ctx.draw(overlay,in:rect)
        return ctx.makeImage()
    }
}

@MainActor extension Desk {
    /// Selecting a new account immediately drops the old face. A late reply
    /// may neither repaint the new user nor recreate a forgotten cache file.
    func syncPortrait(from known:URL?=nil,force:Bool=false,manual:Bool=false) {
        guard !preview else {return}
        let id=account?.id ?? ""
        let changed = portraitID != id
        guard changed || force || Date().timeIntervalSince(portraitDate)>120 else {return}
        portraitTask?.cancel()
        portraitDate=Date()
        portraitID=id
        if changed {portrait=ProfileSkin.cached(layout,id)}
        guard ProfileSkin.player(id) != nil else {portrait=nil;return}
        portraitTask=Task { [weak self] in
            do {
                let target:URL?
                if let known {target=known} else {target=try await ProfileSkin.resolve(id)}
                var bytes:Data?
                if let target {bytes=try await ProfileSkin.fetch(target)}
                try Task.checkCancellation()
                guard let self,self.account?.id==id else {return}
                if let bytes {
                    self.portrait=ProfileSkin.decode(bytes)
                    try? ProfileSkin.store(bytes,self.layout,id)
                } else {
                    self.portrait=nil
                    ProfileSkin.clear(self.layout,id)
                }
                if manual {self.notify("角色皮肤已刷新。")}
            } catch {
                guard let self,!Task.isCancelled,self.account?.id==id else {return}
                if manual {self.notify("暂时无法刷新皮肤，已保留原头像。",error:true)}
            }
        }
    }
}
