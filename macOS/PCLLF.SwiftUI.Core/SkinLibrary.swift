// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import UniformTypeIdentifiers

struct Wardrobe:Decodable {
    struct Texture:Decodable,Identifiable {
        let id,name:String
        let width,height:Int
        let slim:Bool
    }
    let folder:String
    let entries:[Texture]
    let active,picked:String?
    let errors:[String]
    func file(_ id:String)->URL {URL(fileURLWithPath:folder).appendingPathComponent(id)}
}

enum SkinPreview {
    static func image(_ url:URL)->CGImage? {
        guard let values = try? url.resourceValues(forKeys:[.isRegularFileKey,.fileSizeKey,.isSymbolicLinkKey]),
              values.isRegularFile == true,values.isSymbolicLink == false,(values.fileSize ?? Int.max) <= 4194304,
              let source = CGImageSourceCreateWithURL(url as CFURL,nil) else {return nil}
        return CGImageSourceCreateImageAtIndex(source,0,nil)
    }
    static func head(_ url:URL)->NSImage? {
        image(url).flatMap(head)
    }
    static func head(_ png:CGImage)->NSImage? {
        guard png.width == 64,
              let canvas = CGContext(data:nil,width:128,height:128,bitsPerComponent:8,bytesPerRow:0,
                space:CGColorSpaceCreateDeviceRGB(),bitmapInfo:CGImageAlphaInfo.premultipliedLast.rawValue) else {return nil}
        canvas.interpolationQuality = .none
        for x in [8,40] {
            if let face = png.cropping(to:.init(x:x,y:8,width:8,height:8)) {
                canvas.draw(face,in:.init(x:0,y:0,width:128,height:128))
            }
        }
        guard let result = canvas.makeImage() else {return nil}
        return NSImage(cgImage:result,size:.init(width:128,height:128))
    }
    static func capeFront(_ png:CGImage)->CGImage? {
        let unit = png.width/64
        guard unit > 0 else {return nil}
        return png.cropping(to:.init(x:unit,y:unit,width:10*unit,height:16*unit))
    }
}

// Pixel-aligned skin atlas. Drag the preview to turn the model. Each exposed
// face samples its own UV rectangle, including the raised outer skin layer.
private struct SkinFigure:View {
    let texture:CGImage
    let slim:Bool
    var interactive = false
    var cape:CGImage?
    var showBack = false
    @State private var angle = -0.28
    @GestureState private var drag:CGFloat = 0
    var body:some View {
        Canvas {context,bounds in
            let a = interactive ? CGFloat(angle)+drag+(showBack ? .pi:0):0
            let facing = cos(a) >= 0
            let c = abs(cos(a)),s = abs(sin(a))
            let scale = min(bounds.width/20,bounds.height/34)
            context.translateBy(x:bounds.width/2,y:bounds.height/2-16*scale)
            context.scaleBy(x:scale,y:scale)
            func face(_ x:Int,_ y:Int,_ w:Int,_ h:Int,_ rect:CGRect,_ shade:Double = 0) {
                guard rect.width > 0.01,let piece = texture.cropping(to:CGRect(x:x,y:y,width:w,height:h)) else {return}
                context.draw(Image(decorative:piece,scale:1).interpolation(.none),in:rect)
                if shade > 0 {context.fill(Path(rect),with:.color(Color.black.opacity(shade)))}
            }
            func part(_ u:Int,_ v:Int,_ w:Int,_ h:Int,_ d:Int,_ offset:CGFloat,_ y:CGFloat,_ raised:CGFloat = 0) {
                let front = CGFloat(w)*c,side = CGFloat(d)*s
                let left = offset*cos(a)-(front+side)/2
                let rect = CGRect(x:left+(sin(a)<0 ? side:0),y:y,width:front,height:CGFloat(h))
                let edge = CGRect(x:left+(sin(a)<0 ? 0:front),y:y,width:side,height:CGFloat(h))
                face(u+d+(facing ? 0:w+d),v+d,w,h,rect.insetBy(dx:-raised*c,dy:-raised))
                face(u+(sin(a)<0 ? 0:w+d),v+d,d,h,edge.insetBy(dx:-raised*s,dy:-raised),raised == 0 ? 0.18:0)
            }
            let width = slim ? 3:4
            let joint = 4+CGFloat(width)/2
            let modern = texture.height == 64
            func cloak() {
                guard let cape,let piece = SkinPreview.capeFront(cape),c > 0.005 else {return}
                let rect = CGRect(x:3.1*sin(a)-5*c,y:8,width:10*c,height:16)
                context.draw(Image(decorative:piece,scale:1).interpolation(.none),in:rect)
            }
            if facing {cloak()}
            func limb(_ left:Bool) {
                part(left && modern ? 32:40,left && modern ? 48:16,width,12,4,left ? joint:-joint,8)
                if modern {part(left ? 48:40,left ? 48:32,width,12,4,left ? joint:-joint,8,0.14)}
            }
            limb(sin(a) > 0)
            part(0,16,4,12,4,-2,20)
            part(modern ? 16:0,modern ? 48:16,4,12,4,2,20)
            part(16,16,8,12,4,0,8)
            if modern {
                part(0,32,4,12,4,-2,20,0.14)
                part(0,48,4,12,4,2,20,0.14)
                part(16,32,8,12,4,0,8,0.14)
            }
            limb(sin(a) <= 0)
            if !facing {cloak()}
            part(0,0,8,8,8,0,0)
            part(32,0,8,8,8,0,0,0.28)
        }.contentShape(Rectangle())
            .gesture(DragGesture().updating($drag){v,pos,_ in pos = v.translation.width/60}
                .onEnded{v in angle += v.translation.width/60},including:interactive ? .all:.none)
    }
}

struct SkinLibraryPage:View {
    @EnvironmentObject var store:WorkbenchStore
    @Environment(\.workbench) var style
    let side,inset:CGFloat
    @State private var wardrobe:Wardrobe?
    @State private var cape = false
    @State private var selectedID:String?
    @State private var target = ""
    @State private var appearance:AccountAppearance?
    @State private var remoteSkin:CGImage?
    @State private var remoteCape:CGImage?
    @State private var change:AppearanceChange?
    @State private var remoteProblem:String?
    @State private var readingAppearance = false
    @State private var busy = false
    @State private var rename = ""
    @State private var renamingID:String?
    @State private var renameError:String?
    @State private var hovering:String?
    @FocusState private var nameFocused:Bool
    @FocusState private var cardFocused:String?
    @State private var deleting = false
    @State private var revision = 0
    private var account:GameAccount? {store.resolvePlayer(target)}
    private var microsoftCapes:Bool {cape && account?.mode == .microsoft}
    private var site:ExternalProfile? {store.externalProfiles.first{$0.id == target}}
    private var choices:[GameAccount] {
        let active = store.resolvePlayer(store.workspacePlayerID)
        return [active].compactMap{$0}.filter{$0.mode != .offline}+store.offlineChoices
    }
    private var picked:Wardrobe.Texture? {wardrobe?.entries.first(where:{$0.id == selectedID})}
    private var defaultSkin:CGImage? {Artwork.image("Steve").cgImage(forProposedRect:nil,context:nil,hints:nil)}
    private var texture:CGImage? {
        if !cape,let wardrobe,let picked {return SkinPreview.image(wardrobe.file(picked.id))}
        return remoteSkin ?? defaultSkin
    }
    private var cloak:CGImage? {
        if cape,!microsoftCapes,let wardrobe,let picked {return SkinPreview.image(wardrobe.file(picked.id))}
        return remoteCape
    }
    var body:some View {
        HStack(spacing:inset) {
            sidebar.frame(width:side).frosted()
            VStack(alignment:.leading,spacing:16) {
                Text("皮肤库").font(.system(size:22,weight:.semibold)).padding(.top,6)
                    .background {CaptionFrost().padding(-6).blur(radius:6)}
                HStack(spacing:6) {
                    AccountPill(text:"皮肤",primary:!cape){cape = false}
                    AccountPill(text:"披风",primary:cape){cape = true}
                    Spacer()
                    if !microsoftCapes {
                        AccountIcon(icon:"arrow.down.to.line",title:"导入 PNG",size:34,primary:true){chooseFiles()}
                        if !cape {
                            AccountIcon(icon:"person.crop.square",title:"导入默认角色皮肤",size:34) {
                                update("import",["files":[Package.resources.appendingPathComponent("Steve.png").path]])
                            }
                        }
                    }
                    AccountIcon(icon:"person.crop.circle.badge.plus",title:cape ? "导入当前披风":"导入角色皮肤",size:34) {
                        importCurrent()
                    }.disabled(readingAppearance || account == nil || (account?.mode != .offline && (cape ? appearance?.cape:appearance?.skin) == nil))
                    AccountIcon(icon:"folder",title:"打开文件夹",size:34){update("folder")}
                    AccountIcon(icon:"arrow.clockwise",title:"刷新",size:34){revision += 1}
                }.disabled(busy || renamingID != nil)
                if let remoteProblem {
                    Text(remoteProblem).font(.callout).foregroundStyle(.orange).fixedSize(horizontal:false,vertical:true)
                }
                if microsoftCapes {
                    if let appearance {
                        MicrosoftCapeGrid(items:appearance.capes) {change = .cape($0)}
                            .disabled(busy || readingAppearance || store.locked)
                    } else {
                        if readingAppearance {ProgressView("正在读取正版披风…")}
                        else {Action(title:"刷新正版披风",symbol:"arrow.clockwise"){revision += 1}}
                        Spacer()
                    }
                } else if let wardrobe,!wardrobe.entries.isEmpty {
                    ScrollViewReader {reader in
                        ScrollView {
                            LazyVGrid(columns:[GridItem(.adaptive(minimum:132,maximum:148),spacing:12)],alignment:.leading,spacing:12) {
                                ForEach(wardrobe.entries) {entry in card(entry,in:wardrobe).id(entry.id)}
                            }.padding(4)
                        }.onChange(of:renamingID) {id in
                            if let id {reader.scrollTo(id,anchor:.center)}
                        }
                    }
                } else {
                    VStack(spacing:12) {
                        Spacer()
                        LauncherGlyph(symbol:"tshirt",size:42)
                        Text(cape ? "还没有披风":"皮肤库是空的").font(.system(size:18,weight:.semibold))
                        Text(cape ? "导入 64×32（或其整数倍）的 PNG 披风":"导入 64×64 或 64×32 的 PNG 皮肤，也可以直接拖到这里")
                            .font(.system(size:12.5)).opacity(0.8).multilineTextAlignment(.center)
                        AccountPill(text:"导入",primary:true){chooseFiles()}
                        Spacer()
                    }.padding(16).frame(maxWidth:.infinity).frosted(radius:18)
                }
            }.frame(maxWidth:.infinity,maxHeight:.infinity)
                .dropDestination(for:URL.self) {urls,_ in
                    guard !microsoftCapes,!busy,renamingID == nil,!urls.isEmpty,urls.allSatisfy(\.isFileURL) else {return false}
                    update("import",["files":urls.map(\.path)])
                    return true
                }
        }.padding(inset)
        .onAppear {
            target = store.resolvePlayer(store.workspacePlayerID)?.mode == store.accountMode ? store.workspacePlayerID:GameAccount.demo.id
        }
        .task(id:target+"#"+String(revision)) {
            guard !store.preview,let account else {return}
            await loadAppearance(for:account)
        }
        .task(id:String(cape)+"#"+target+"#"+String(revision)) {
            guard !store.preview,!target.isEmpty else {return}
            await load()
        }
        .onChange(of:cape) {_ in wardrobe = nil;selectedID = nil}
        .onChange(of:target) {_ in wardrobe = nil;selectedID = nil;appearance = nil;remoteSkin = nil;remoteCape = nil}
        .alert(item:$change) {action in
            let selected = account ?? .demo
            return Alert(title:Text(action.title),message:Text(verbatim:action.message(for:selected)),
                         primaryButton:.default(Text("确认")){apply(action,for:selected)},secondaryButton:.cancel(Text("取消")))
        }
        .alert("从皮肤库移除「"+(picked?.name ?? "")+"」？",isPresented:$deleting) {
            Button("取消",role:.cancel){}
            Button("移除",role:.destructive){update("remove")}
        } message:{Text("只移除库中的副本，导入时选择的原文件不受影响。")}
    }
    private func beginRename(_ entry:Wardrobe.Texture) {
        guard !busy,!store.preview,renamingID == nil else {return}
        selectedID = entry.id
        renameError = nil
        rename = entry.name
        renamingID = entry.id
    }
    private func finishRename() {
        nameFocused = false
        renamingID = nil
        renameError = nil
        cardFocused = selectedID
    }
    private func saveRename() {
        guard !busy,let id = renamingID,let picked,picked.id == id else {return}
        let name = rename.trimmingCharacters(in:.whitespacesAndNewlines)
        guard !name.isEmpty else {renameError = "请输入名称。";nameFocused = true;return}
        if name == picked.name {finishRename();return}
        update("rename",["id":id,"name":name])
    }
    private func card(_ entry:Wardrobe.Texture,in library:Wardrobe)->some View {
        let editing = renamingID == entry.id
        let tools = (hovering == entry.id || cardFocused == entry.id) && renamingID == nil
        return VStack(spacing:7) {
            Button {selectedID = entry.id} label:{
                VStack(spacing:7) {
                    preview(library.file(entry.id),slim:entry.slim).frame(width:62,height:120)
                    if !editing {Text(entry.name).lineLimit(1).font(.system(size:13.5,weight:.semibold))}
                }.frame(maxWidth:.infinity).contentShape(Rectangle())
            }.buttonStyle(Feedback()).focused($cardFocused,equals:entry.id)
                .accessibilityLabel(entry.name).disabled(busy || renamingID != nil)
                .contextMenu {
                    Button("重命名"){beginRename(entry)}
                    Button("移除",role:.destructive){selectedID = entry.id;deleting = true}
                }
            if editing {
                TextField(cape ? "披风名称":"皮肤名称",text:$rename)
                    .textFieldStyle(.plain).multilineTextAlignment(.center)
                    .padding(4).background(style.selection,in:RoundedRectangle(cornerRadius:6))
                    .focused($nameFocused).disabled(busy)
                    .onSubmit {saveRename()}.onExitCommand {if !busy {finishRename()}}
                    .onChange(of:rename) {_ in renameError = nil}
                    .onAppear {nameFocused = true}
                if let renameError {
                    Text(renameError).font(.caption).foregroundStyle(.red).fixedSize(horizontal:false,vertical:true)
                }
            }
            Text((library.active == entry.id ? "使用中 · ":"")+"\(entry.width)×\(entry.height)")
                .font(.system(size:11.5)).opacity(0.8)
        }.padding(12).frame(maxWidth:.infinity).frosted()
            .overlay(RoundedRectangle(cornerRadius:12).strokeBorder(style.ink.opacity(entry.id==selectedID ? 0.88:0),lineWidth:2))
            .overlay(alignment:.top) {
                if editing || tools {
                    HStack {
                        if editing {
                            AccountIcon(icon:"checkmark",title:"保存名称",size:30,primary:true){saveRename()}
                            Spacer()
                            AccountIcon(icon:"xmark",title:"取消重命名",size:30){finishRename()}
                        } else {
                            AccountIcon(icon:"pencil",title:"重命名",size:30){beginRename(entry)}
                            Spacer()
                            AccountIcon(icon:"trash",title:"移除",size:30){selectedID = entry.id;deleting = true}
                        }
                    }.padding(6).disabled(busy || store.preview)
                }
            }
            .onHover {inside in
                if inside {hovering = entry.id} else if hovering == entry.id {hovering = nil}
            }.animation(style.fade,value:tools)
    }
    @ViewBuilder private func preview(_ url:URL,slim:Bool)->some View {
        if let png = SkinPreview.image(url) {
            if cape,let cropped = SkinPreview.capeFront(png) {Image(decorative:cropped,scale:1).resizable().interpolation(.none).scaledToFit()}
            else {SkinFigure(texture:png,slim:slim)}
        }
    }
    private var sidebar:some View {
        VStack(spacing:8) {
            HStack(spacing:10) {
                AccountIcon(icon:"chevron.left",title:"返回游戏账号",size:32){store.skinLibraryOpen = false}
                Text("皮肤库").font(.system(size:20,weight:.semibold))
                Spacer()
            }
            Spacer(minLength:0)
            if let texture {
                ZStack(alignment:.bottom) {
                    Ellipse().fill(.black.opacity(0.2)).frame(width:140,height:18).blur(radius:8)
                    SkinFigure(texture:texture,slim:cape ? appearance?.skin?.slim == true:picked?.slim == true,
                               interactive:true,cape:cloak,showBack:cape).id(cape)
                }.frame(maxHeight:238)
            }
            Text(microsoftCapes ? (appearance?.capes.first(where:\.active)?.name ?? NativeText.localized("不显示披风")):picked?.name ?? (cape ? NativeText.localized("不显示披风"):"Steve"))
                .font(.system(size:19,weight:.semibold)).lineLimit(1)
            if let picked,!microsoftCapes {
                Text("\(picked.width)×\(picked.height)").font(.system(size:12.5)).opacity(0.8)
                HStack(spacing:6) {
                    if !cape {
                        ForEach([false,true],id:\.self) {slim in
                            AccountPill(text:slim ? "纤细":"标准",primary:picked.slim == slim) {update("model",["slim":slim])}
                        }
                    }
                    AccountIcon(icon:"pencil",title:"重命名",size:30){beginRename(picked)}
                    AccountIcon(icon:"trash",title:"移除",size:30){deleting = true}
                }.disabled(busy || renamingID != nil)
            }
            Spacer(minLength:0)
            GlassChoice(title:"选择游戏角色",selection:$target,values:choices.map(\.id),verbatimValues:true) {id in
                let item = choices.first{$0.id == id}
                return (item?.mode.rawValue ?? "")+" · "+(item?.name ?? "未选择")
            }.disabled(busy || renamingID != nil)
            accountActions.disabled(busy || renamingID != nil || store.preview || store.locked)
        }.padding(.horizontal,16).padding(.top,18).padding(.bottom,14)
    }
    private func chooseFiles() {
        let dialog = NSOpenPanel()
        dialog.allowedContentTypes = [.png]
        dialog.allowsMultipleSelection = true
        guard dialog.runModal() == .OK else {return}
        update("import",["files":dialog.urls.map(\.path)])
    }
    @ViewBuilder private var accountActions:some View {
        if let account {
            switch account.mode {
            case .offline:
                HStack(spacing:6) {
                    AccountPill(text:"应用到角色",primary:true){update("apply")}.disabled(picked == nil)
                    if wardrobe?.active != nil {AccountPill(text:"恢复默认"){update("apply",["id":""])}}
                }
                Text("下次启动游戏时生效 · 保留试玩限制").font(.caption).opacity(0.78)
            case .microsoft:
                if microsoftCapes {Text("选择这个正版账号拥有的披风").font(.caption).opacity(0.8)}
                else {
                    AccountPill(text:"上传到正版账号",primary:true){if let picked {change = .upload(picked)}}
                        .disabled(picked == nil || readingAppearance)
                    Text("上传前会再次确认角色和接收地址").font(.caption).opacity(0.8)
                }
            case .external:
                AccountPill(text:"前往站点衣柜",primary:true) {
                    if let server = site?.server,let url = AccountAppearance.wardrobe(for:server) {change = .wardrobe(url)}
                }
                Text("在网站更换皮肤或披风后，点击刷新。").font(.caption).opacity(0.8)
            }
        }
    }
    private func importCurrent() {
        guard let account else {return}
        if account.mode == .offline {
            if let wardrobe,let active = wardrobe.active,wardrobe.entries.contains(where:{$0.id == active}) {
                update("duplicate",["id":active,"name":account.name])
            } else if !cape {update("import",["files":[Package.resources.appendingPathComponent("Steve.png").path]])}
            else {store.show("这个离线角色还没有披风。")}
        } else if let texture = cape ? appearance?.cape:appearance?.skin {change = .obtain(texture,cape)}
    }
    private func apply(_ action:AppearanceChange,for selected:GameAccount) {
        guard !busy,!store.preview,!store.locked,account == selected else {return}
        busy = true
        Task {
            defer {busy = false}
            do {
                switch action {
                case .obtain(let image,let importingCape):
                    guard importingCape == cape else {return}
                    let id = try await store.importAppearance(image,cape:importingCape,for:selected)
                    await load()
                    selectedID = id
                    if !cape,let wardrobe,let imported = SkinPreview.image(wardrobe.file(id)) {
                        remoteSkin = imported
                        AccountPortrait.set(imported,for:selected)
                        store.appearanceRevision += 1
                    }
                    store.show("已导入皮肤库 · "+id)
                case .wardrobe(let url):
                    guard let profile = site,profile.player == selected else {throw AccountError.invalidProfile}
                    let approved = try await store.externalAccounts.approvedEndpoint(for:profile)
                    guard url == AccountAppearance.wardrobe(for:approved),NSWorkspace.shared.open(url) else {
                        throw WorkbenchError("无法打开站点衣柜。")
                    }
                    if let picked,let wardrobe {NSWorkspace.shared.activateFileViewerSelecting([wardrobe.file(picked.id)])}
                case .upload,.cape:
                    let result = try await store.accountAppearance(selected,change:action)
                    guard account == selected else {return}
                    withAnimation(style.spring) {appearance = result}
                    remoteProblem = nil
                    store.show(cape ? "正版披风已更新":"皮肤已上传到正版账号")
                    await loadOfficialTextures(result,for:selected)
                }
            } catch {store.failure = Message(text:error.localizedDescription)}
        }
    }
    private func loadOfficialTextures(_ result:AccountAppearance,for selected:GameAccount) async {
        let skin = try? await result.skin?.preview(cape:false)
        guard !Task.isCancelled,account == selected else {return}
        remoteSkin = skin
        if let skin {AccountPortrait.set(skin,for:selected);store.appearanceRevision += 1}
        let cloak = try? await result.cape?.preview(cape:true)
        guard !Task.isCancelled,account == selected else {return}
        remoteCape = cloak
    }
    private func loadAppearance(for selected:GameAccount) async {
        remoteProblem = nil
        readingAppearance = true
        defer {if !Task.isCancelled {readingAppearance = false}}
        do {
            if selected.mode == .offline {
                for isCape in [false,true] {
                    let current:Wardrobe = try await Core.call(.skins,["root":store.storage.directory.path,
                        "player":selected.name,"cape":isCape])
                    guard !Task.isCancelled,selected == account else {return}
                    let png = current.active.flatMap {id -> CGImage? in
                        guard current.entries.contains(where:{$0.id == id}) else {return nil}
                        return SkinPreview.image(current.file(id))
                    }
                    if isCape {remoteCape = png} else {remoteSkin = png}
                }
                return
            }
            let result = try await store.accountAppearance(selected)
            guard !Task.isCancelled,account == selected else {return}
            appearance = result
            if selected.mode == .microsoft {await loadOfficialTextures(result,for:selected)}
        } catch where Task.isCancelled {return}
        catch {remoteProblem = error.localizedDescription}
    }
    private func update(_ action:String,_ extra:Parameters = [:]) {
        guard !busy,!store.preview else {return}
        busy = true
        Task {defer {busy = false};await load(action,extra)}
    }
    private func load(_ action:String = "list",_ extra:Parameters = [:]) async {
        var input:Parameters = ["root":store.storage.directory.path,"player":account?.mode == .offline ? account?.name ?? "":"",
                                "cape":cape,"action":action,"id":selectedID ?? ""]
        input.merge(extra){_,new in new}
        do {
            let result:Wardrobe = try await Core.call(.skins,input)
            guard !Task.isCancelled,action != "list" || renamingID == nil else {return}
            wardrobe = result
            selectedID = result.picked ?? result.active ?? result.entries.first?.id
            if action == "rename" {finishRename()}
            if action != "list" {store.appearanceRevision += 1}
            if action == "apply" || action == "remove" || action == "rename" {
                if account?.mode == .offline {revision += 1}
            }
            if action == "folder" {NSWorkspace.shared.open(URL(fileURLWithPath:result.folder))}
            if !result.errors.isEmpty {store.failure = Message(text:result.errors.prefix(3).joined(separator:"\n"))}
        } catch where Task.isCancelled {return}
        catch {
            if action == "rename" {
                renameError = error.localizedDescription
                nameFocused = true
            } else {store.failure = Message(text:error.localizedDescription)}
        }
    }
}
