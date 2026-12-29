// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

struct AccountAppearance:Decodable {
    static let official = "https://api.minecraftservices.com/minecraft/profile"
    struct Texture:Decodable,Equatable {
        let url:String
        let slim:Bool
        func preview(cape:Bool) async throws -> CGImage {
            struct Result:Decodable {let data:Data}
            let result:Result = try await Core.call(.account,["provider":"appearance","step":"previewTexture","url":url,"cape":cape])
            guard let source = CGImageSourceCreateWithData(result.data as CFData,nil),
                  let image = CGImageSourceCreateImageAtIndex(source,0,nil) else {throw WorkbenchError("无法预览材质。")}
            return image
        }
    }
    struct Cape:Decodable,Identifiable {
        let id,name:String
        let active:Bool
        let image:Texture?
    }
    let id,name:String
    let skin,cape:Texture?
    let capes:[Cape]
    static func wardrobe(for address:String)->URL? {
        guard var url = URLComponents(string:address),url.scheme == "https",url.host != nil,url.user == nil,
              url.password == nil,url.query == nil,url.fragment == nil else {return nil}
        if let range = url.path.range(of:"/api/yggdrasil",options:[.caseInsensitive,.backwards]) {
            url.path = String(url.path[..<range.lowerBound])+"/user/closet"
        } else {url.path = "/"}
        return url.url
    }
}

enum AppearanceChange:Identifiable {
    case upload(Wardrobe.Texture)
    case cape(AccountAppearance.Cape?)
    case obtain(AccountAppearance.Texture,Bool)
    case wardrobe(URL)
    var id:String {title}
    var title:String {
        switch self {
        case .upload:return "上传正版皮肤？"
        case .cape(let item):return item == nil ? "隐藏正版披风？":"切换正版披风？"
        case .obtain:return "导入角色纹理？"
        case .wardrobe:return "前往站点衣柜？"
        }
    }
    func message(for account:GameAccount)->String {
        switch self {
        case .upload(let skin):
            return NativeText.format("将「{0}」以{1}模型上传到 {2}，替换当前皮肤。\n{3}",skin.name,NativeText.localized(skin.slim ? "纤细":"标准"),account.name,AccountAppearance.official)
        case .cape(let item):
            return (item.map{NativeText.format("为 {0} 启用「{1}」。",account.name,$0.name)} ?? NativeText.format("隐藏 {0} 当前的披风。",account.name))+"\n"+AccountAppearance.official
        case .obtain(let image,_):
            return NativeText.format("将 {0} 的纹理下载到本机皮肤库。此下载不会携带账号凭据。请核对地址。\n{1}",account.name,image.url)
        case .wardrobe(let url):
            return NativeText.format("将打开 {0} 的站点。可在站内更换外观，启动器不会自动上传文件。\n{1}",account.name,url.absoluteString)
        }
    }
}

extension WorkbenchStore {
    func accountAppearance(_ account:GameAccount,change:AppearanceChange? = nil) async throws -> AccountAppearance {
        guard !preview,account.id == workspacePlayerID,resolvePlayer(account.id) == account else {throw AccountError.invalidProfile}
        var fields:Parameters = ["provider":"appearance","expectedID":account.gameUUID]
        switch account.mode {
        case .offline:throw AccountError.invalidProfile
        case .external:
            guard change == nil,let profile = externalProfiles.first(where:{$0.id == account.id}) else {throw AccountError.invalidProfile}
            let endpoint = try await externalAccounts.approvedEndpoint(for:profile)
            fields["step"] = "siteProfile"
            fields["server"] = endpoint
            fields["approvedServer"] = endpoint
        case .microsoft:
            let token = try await accounts.refresh(account)
            guard token.account.id == account.id,token.account.mode == .microsoft else {throw AccountError.invalidProfile}
            fields["approvedServer"] = AccountAppearance.official
            fields["accessToken"] = token.accessToken
            switch change {
            case .none:fields["step"] = "microsoftProfile"
            case .upload(let skin):
                fields["step"] = "uploadSkin"
                fields["id"] = skin.id
                fields["root"] = storage.directory.path
            case .cape(let selected):
                fields["step"] = "chooseCape"
                fields["capeID"] = selected?.id ?? ""
            default:throw AccountError.invalidProfile
            }
        }
        try Task.checkCancellation()
        guard account.id == workspacePlayerID,resolvePlayer(account.id) == account else {throw AccountError.invalidProfile}
        let response:AccountAppearance = try await Core.call(.account,fields)
        guard response.id == account.gameUUID else {throw AccountError.invalidProfile}
        return response
    }

    func importAppearance(_ image:AccountAppearance.Texture,cape:Bool,for account:GameAccount) async throws -> String {
        guard !preview,account.id == workspacePlayerID,resolvePlayer(account.id) == account else {throw AccountError.invalidProfile}
        struct Imported:Decodable {let id:String}
        let reply:Imported = try await Core.call(.account,["provider":"appearance","step":"importTexture",
            "root":storage.directory.path,"site":account.mode == .external,"approvedTexture":image.url,"url":image.url,
            "cape":cape,"slim":image.slim,"name":account.name+(cape ? " 披风":"")])
        return reply.id
    }
}

@MainActor enum AccountPortrait {
    private static let cache:NSCache<NSString,NSImage> = {
        let cache = NSCache<NSString,NSImage>()
        cache.countLimit = 64
        return cache
    }()
    static func get(_ account:GameAccount)->NSImage? {cache.object(forKey:account.id as NSString)}
    static func set(_ image:CGImage?,for account:GameAccount) {
        if let image,let head = SkinPreview.head(image) {cache.setObject(head,forKey:account.id as NSString)}
        else {cache.removeObject(forKey:account.id as NSString)}
    }
}

struct MicrosoftCapeGrid:View {
    @Environment(\.workbench) private var style
    let items:[AccountAppearance.Cape]
    let select:(AccountAppearance.Cape?)->Void
    var body:some View {
        ScrollView {
            LazyVGrid(columns:[GridItem(.adaptive(minimum:132,maximum:148),spacing:12)],alignment:.leading,spacing:12) {
                tile(nil,active:!items.contains(where:\.active))
                ForEach(items) {item in tile(item,active:item.active)}
            }.padding(4)
            if items.isEmpty {Text("此账号暂时没有可用披风。").font(.callout).opacity(0.85).padding()}
        }
    }
    private func tile(_ item:AccountAppearance.Cape?,active:Bool)->some View {
        Button {if !active {select(item)}} label:{
            VStack(spacing:8) {
                CapePicture(texture:item?.image,empty:item == nil).frame(height:112)
                Text(item?.name ?? NativeText.localized("不显示披风")).font(.system(size:13.5,weight:.semibold)).lineLimit(1)
                Text(active ? "使用中":"选择此项").font(.system(size:11.5)).opacity(0.82)
            }.padding(12).frame(maxWidth:.infinity).frosted()
                .overlay(RoundedRectangle(cornerRadius:12).strokeBorder(style.ink.opacity(active ? 0.85:0),lineWidth:2))
        }.buttonStyle(Feedback()).accessibilityAddTraits(active ? .isSelected:[])
    }
}

struct CapePicture:View {
    let texture:AccountAppearance.Texture?
    let empty:Bool
    @State private var image:CGImage?
    @State private var failed = false
    var body:some View {
        Group {
            if let image {Image(decorative:image,scale:1).resizable().interpolation(.none).scaledToFit()}
            else if empty || texture == nil || failed {Image(systemName:empty ? "nosign":"photo").font(.system(size:28)).opacity(0.7)}
            else {ProgressView().controlSize(.small)}
        }.task(id:texture?.url) {
            image = nil
            failed = false
            guard let texture else {return}
            let value = try? await texture.preview(cape:true)
            guard !Task.isCancelled else {return}
            image = value.flatMap(SkinPreview.capeFront)
            failed = image == nil
        }
    }
}
