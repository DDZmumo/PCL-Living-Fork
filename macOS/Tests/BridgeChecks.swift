// SPDX-License-Identifier: MPL-2.0
import Foundation
import CoreGraphics

extension Tests {
    @MainActor static func bridge(_ original:Layout) async throws {
        let layout = Layout(original.home.plus("LF 桥接测试"))
        try layout.prepare()
        try expect(classic.logo=="PCL-LF" && classic.tabs.map(\.caption)==["启动","下载","收藏","联机","设置","更多"],"LF original tab strip")
        try expect(classic.node("FormMain","PanTitle").units("Height")==48 && classic.pages["PageLaunchLeft"]?.first?["Width"]=="300","Classic dimensions")
        let tabs=classic.tabs.compactMap{Screen.byTag[$0["Tag"] ?? ""]}
        try expect(tabs==Screen.primary,"classic FormMain commands")
        try expect(classic.tabs.map(\.caption)==Screen.primary.map(\.rawValue),"shared navigation labels")
        try expect(GlassLayout.width(home:true,progress:1)==304 && GlassLayout.width(home:false,progress:1)==254,"upstream workbench dimensions")
        try expect(tabs.allSatisfy{!$0.detail} && Screen.library.detail && Screen.instance.detail && Screen.account.detail,"detail pages have a return path")
        try expect(GlassLayout.navigation.map{$0.0}==Screen.primary,"workbench rail source order")
        try expect(GlassLayout.navigation.map{$0.1}==Screen.primary.map(\.rawValue),"workbench rail labels")
        try expect(GlassLayout.value("RailExpandedWidth")==168 && GlassLayout.value("RailCollapsedWidth")==64,"workbench sidebar widths")
        for size in [CGSize(width:408,height:330),CGSize(width:532,height:390),
                     CGSize(width:641,height:528),CGSize(width:1568,height:717)] {
            let deck=ProfileDeckLayout(size)
            try expect(deck.width<=size.width && deck.height<=size.height && deck.offset(0)==0 && deck.scale(0)==1,"centered front card")
            try expect((1...4).allSatisfy { d in
                deck.offset(-d) == -deck.offset(d) && deck.scale(-d)==deck.scale(d) &&
                deck.offset(d)+deck.width*deck.scale(d)/2 <= size.width/2+0.5 &&
                deck.scale(d)<deck.scale(d-1) && deck.offset(d)>deck.offset(d-1)
            },"account previews stay within the deck, on both sides")
        }
        try sidebarColors()
        let model=Desk(layout:layout,preview:true)
        model.areaSettings="ItemUI";model.change(.settings)
        try expect(WorkbenchSide.heading(model)=="个性化","workbench settings")
        model.prefs.loginLegacyName=["TestUser"];model.prefs.selected="instance-one"
        let activity=Activity(title:"fixture",progress:0.48)
        model.activity=activity
        model.prefs.modern=false;model.prefs.modern=true
        try expect(model.accountLabel=="TestUser" && model.prefs.selected=="instance-one" && model.activity?.id==activity.id && model.areaSettings=="ItemUI","switching shells preserves running tasks, accounts and instances")
        for page in ["PageSetupLeft","PageInstanceLeft","ClassicOther","ClassicAccounts","PageDownloadLeft","FolderActions"] {
            let rows = classic.pages[page]?.filter{$0["Kind"]=="MyListItem"} ?? []
            try expect(!rows.isEmpty,"Classic page "+page)
            for r in rows {try expect(LFIcon.hasGeometry(r.logo),"missing geometry "+page+" "+r.controlName)}
        }
        for icon in classic.icons.keys.sorted() {try expect(LFIcon.hasGeometry(icon),"invalid geometry "+icon)}
        try expect(classic.title("PageInstanceKeybindings","SearchBox") == "搜索按键 / 模组名 / 文件名","search placeholder")
        try expect(LFHelp.all.count==40 && Set(LFHelp.all.map(\.id)).count==40,"bundled PCL help")
        try expect(classic.image("Branding/DefaultBackgroundNight.png") != nil && classic.image("Branding/DefaultBackground.png") != nil,"bundled theme artwork")
        let verified = try await CoreBridge.identify([])
        try expect(verified.isEmpty,"Mac ARM64 PCLCS identity")
        let version = "1.21.11"
        let folder = layout.game.plus("versions/"+version)
        try folder.makeDir()
        let entry = Instance(root:layout.game,name:version,game:folder,base:version,loader:.vanilla,loaderVersion:"",java:21,kind:"release",origin:.owned)
        try folder.plus(version+".json").writeJSON(["id":version,"type":"release","mainClass":"net.minecraft.client.main.Main","libraries":[],"javaVersion":["majorVersion":21]])
        try Data("test".utf8).write(to:folder.plus(version+".jar"))
        let metadata = try await CoreBridge.identify([entry])
        try expect(metadata[entry.id]?.version==version && metadata[entry.id]?.valid==true,"original version recognition")
        var changed = Preferences()
        changed.rememberFolders([entry])
        changed.isolation = false
        changed.perInstance[entry.id] = InstanceOptions(changed)
        changed.launchShowLog = true;changed.launchModDependencyCheck = false
        let effective = changed.forInstance(entry.id)
        try expect(effective.launchShowLog && !effective.launchModDependencyCheck,"global launch choices remain global")
        try expect(Library.scan(layout,prefs:changed,allowSystem:false).first?.game.path==entry.game.path,"new default preserves existing game folder")
        changed.instanceIsolation[entry.id] = false
        try expect(Library.scan(layout,prefs:changed,allowSystem:false).first?.game.path==layout.game.path,"explicit version folder switch")
        let good = try await CoreBridge.call(.name,["name":"Trial123","version":version])
        let bad = try await CoreBridge.call(.name,["name":"","version":version])
        try expect(good.str("message").isEmpty && !bad.str("message").isEmpty,"original name validation")
        let memory = try await CoreBridge.memory(entry)
        try expect(!memory.steps.isEmpty && memory.amount>=1024 && memory.amount<=Preferences.maxRAM,"PCLLF RAM calculation")
        try folder.plus("mods").makeDir()
        let mods = try await CoreBridge.dependencies(entry)
        try expect(mods.count==0 && !mods.hasErrors,"dependency check on empty folder")
        try await optionChecks(entry)
        try await fileChecks(entry,layout)
        try await textureChecks(layout)
        try await previewChecks(layout)
        try await explorerChecks(layout)
    }
    static func optionChecks(_ entry:Instance) async throws {
        let before = try await GameOptions.read(entry)
        try expect(!before.exists && before.bindings.count>=25 && before.definitions.contains{$0.key=="fov"},"classic settings catalog")
        let options = entry.game.plus("options.txt")
        let raw = Data([239,187,191])+Data("version:3700\r\nunknown:user\r\nkey_key.jump:key.keyboard.space\r\n".utf8)
        try raw.write(to:options)
        let defaults = try await GameOptions.read(entry)
        try await GameOptions.write(entry,values:["fov":"80"],expected:defaults.hash)
        let current = try await GameOptions.read(entry)
        try expect(current.entries["fov"]=="80" && current.hash != defaults.hash,"FOV round trip")
        var stale = false
        do {try await GameOptions.write(entry,values:["fov":"85"],expected:defaults.hash)} catch {stale = true}
        try expect(stale,"reject stale options file")
        guard let jump = current.bindings.first(where:{$0.key=="key_key.jump"}) else {throw Issue("missing keybinding")}
        try await current.assign(entry,item:jump,key:"key.keyboard.j")
        let modified = try await GameOptions.read(entry)
        let saved = try Data(contentsOf:options)
        try expect(modified.bindings.first(where:{$0.key==jump.key})?.value=="key.keyboard.j","keybinding update")
        try expect(String(decoding:saved,as:UTF8.self).contains("unknown:user"),"preserve unrelated game settings")
        try expect(saved.starts(with:[239,187,191]),"preserve options BOM")
    }
    static func fileChecks(_ e:Instance,_ layout:Layout) async throws {
        let options = e.game.plus("options.txt")
        let first = try Data(contentsOf:options)
        let marker = e.game.plus("saves/untouched")
        try marker.up.makeDir()
        try Data([123]).write(to:marker)
        let mods = e.game.plus("mods")
        try Data([1]).write(to:mods.plus("1.jar"))
        let created = try await EnvironmentList.request(e,layout:layout,action:"capture",description:"保存现场")
        guard let point = created.points.first else {throw Issue("missing restore point")}
        try expect(point.manual && point.count>0 && point.description=="保存现场","snapshot creation")
        try Data([2]).write(to:mods.plus("2.jar"))
        try fs.removeItem(at:mods.plus("1.jar"))
        try Data("user changes".utf8).write(to:options)
        let restored = try await EnvironmentList.request(e,layout:layout,action:"restore",id:point.id)
        try expect(try Data(contentsOf:options)==first && mods.plus("1.jar").exists && !mods.plus("2.jar").exists,"restore original environment")
        try expect(try Data(contentsOf:marker)==Data([123]),"user saves preserved")
        guard let second = restored.points.first(where:{$0.id != point.id}) else {throw Issue("no rollback point")}
        _ = try await EnvironmentList.request(e,layout:layout,action:"restore",id:second.id)
        try expect(try String(contentsOf:options,encoding:.utf8)=="user changes" && mods.plus("2.jar").exists && !mods.plus("1.jar").exists,"undo restore")
        let clone = "测试副本"
        _ = try e.duplicate(name:clone,selection:CopySelection(),preferences:Preferences(),report:{_,_ in})
        guard let copy = Library.scan(layout,prefs:Preferences(),allowSystem:false).first(where:{$0.name==clone}) else {throw Issue("missing clone")}
        try expect(copy.base==e.base && !copy.game.plus("saves").exists && copy.game.plus("mods/2.jar").exists,"clone omits saves")
        try rejects("can't overwrite another version"){_ = try copy.rename(to:e.name)}
        _ = try copy.rename(to:"新名称")
        let renamed = copy.game.up.plus("新名称")
        try expect(try renamed.plus("新名称.json").json().str("id")=="新名称" && renamed.plus("新名称.jar").exists && !copy.game.exists,"rename files and id")
        try fs.createSymbolicLink(at:mods.plus("link"),withDestinationURL:marker)
        try rejects("refuse linked clone"){_ = try e.duplicate(name:"unsafe",selection:CopySelection(),preferences:Preferences(),report:{_,_ in})}
        try expect(!e.game.up.plus("unsafe").exists,"no partial clone")
    }
    static func sidebarColors() throws {
        guard let canvas=CGContext(data:nil,width:32,height:20,bitsPerComponent:8,bytesPerRow:128,
                                   space:CGColorSpaceCreateDeviceRGB(),bitmapInfo:CGImageAlphaInfo.premultipliedLast.rawValue)
        else {throw Issue("tint bitmap")}
        func sample() -> RailTint.Sample? {canvas.makeImage().flatMap(RailTint.sample)}
        let bounds=CGRect(x:0,y:0,width:32,height:20)
        canvas.clear(bounds)
        try expect(sample()==nil,"a transparent image keeps the default sidebar")
        canvas.setFillColor(red:0.5,green:0.5,blue:0.5,alpha:1)
        canvas.fill(bounds)
        guard let gray=sample() else {throw Issue("neutral sidebar")}
        try expect(abs(gray.red-gray.blue)<0.01 && abs(gray.green-gray.blue)<0.01,"neutral backdrop stays neutral")
        canvas.setFillColor(red:0,green:1,blue:0,alpha:1)
        canvas.fill(CGRect(x:0,y:0,width:10,height:20))
        canvas.setFillColor(red:1,green:0,blue:0,alpha:1)
        canvas.fill(CGRect(x:20,y:0,width:4,height:20))
        guard let green=sample() else {throw Issue("green sidebar")}
        try expect(green.green>0.95 && green.blue<0.05 && green.red<0.05,"dominant wallpaper hue")
    }
    static func textureChecks(_ layout:Layout) async throws {
        let resource = URL(fileURLWithPath:CommandLine.arguments[1]).plus("Resources/Images/Skins/Steve.png")
        let bytes = try Data(contentsOf:resource)
        for slim in [false,true] {
            let tile=SkinTileImage.render(resource,cape:false,slim:slim)
            try expect(tile?.width==16 && tile?.height==32,"classic and slim skin thumbnails")
        }
        let crop=SkinTileImage.render(resource,cape:true,slim:false)
        try expect(crop?.width==10 && crop?.height==16,"cape crop geometry")
        try expect(SkinTileImage.render(layout.cache.plus("missing.png"),cape:false,slim:false)==nil,"missing thumbnail")
        let imported = try await CoreBridge.skins(layout,player:"Trial123",operation:"add",extra:["name":"原版","png":bytes.base64EncodedString()])
        guard let skin = imported.entries.first else {throw Issue("skin import")}
        try expect(skin.width==64 && (skin.height==64 || skin.height==32),"skin size")
        let assigned = try await CoreBridge.skins(layout,player:"Trial123",operation:"assign",extra:["id":skin.id])
        try expect(assigned.appearance?.skinId==skin.id,"appearance selection")
        let removed = try await CoreBridge.skins(layout,player:"Trial123",operation:"remove",extra:["id":skin.id])
        try expect(removed.entries.isEmpty,"texture removal")
    }
    static func previewChecks(_ layout:Layout) async throws {
        let frame = try await CoreBridge.call(.map,["seed":"12345","version":"1.21.4","structure":5,"x":-1408,"z":-1264,"size":128])
        let image = try LFFrame.read(frame)
        try expect(image.width==128 && image.height==128 && !frame.obj("pin").isEmpty,"arm64 seed explorer and structures")
        let world = layout.cache.plus("山海之间")
        try MapFixture.make(world,modern:false,side:64)
        let local = try await CoreBridge.call(.map,["folder":world.path,"cache":layout.cache.plus("WorldPreview").path,"size":128])
        try expect(try LFFrame.read(local).width==128,"Anvil map preview")
        let file = layout.cache.plus("示例.nbt")
        try MapFixture.schematic(file)
        try expect(file.bytes>0,"synthetic NBT")
        let reply = try await CoreBridge.call(.schematic,["path":file.path])
        try expect(try LFFrame.read(reply).width==640 && reply.num("blocks")==1 && reply.num("w")==1,"schematic preview")
        try MapFixture.schematic(file,pavilion:true)
        let pavilion=try await CoreBridge.call(.schematic,["path":file.path,"yaw":45,"pitch":32,"scale":1.0])
        try expect(pavilion.num("blocks")>400 && pavilion.num("w")==17 && pavilion.num("h")==14 && pavilion.num("l")==17,"schematic header and summary")
        let rotated=try await CoreBridge.call(.schematic,["path":file.path,"yaw":20,"pitch":10,"scale":1.2])
        try expect(try LFFrame.read(rotated).height==512 && rotated.str("pixels") != pavilion.str("pixels"),"schematic camera")
    }
}
