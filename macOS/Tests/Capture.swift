// SPDX-License-Identifier: MPL-2.0
// Capture only this process's own content view. No screen recording or user profiles.
import SwiftUI
import AppKit
@MainActor enum Screenshots {
    static var started = false
    static func start(_ w:NSWindow,model:Desk) {
        guard !started,model.preview,let folder = ProcessInfo.processInfo.environment["PCLLF_PREVIEWS"] else { return }
        started = true
        let output = URL(fileURLWithPath:folder)
        try? output.makeDir()
        let path = model.layout.game
        try? model.layout.prepare()
        let resources = ProcessInfo.processInfo.environment["PCLLF_TEST_MANIFEST"]
        let owned = Instance(root:path,name:"1.21.11",game:path.plus("versions/1.21.11"),base:"1.21.11",loader:.fabric,loaderVersion:"0.20.1",java:21,kind:"release",origin:.owned)
        let other = Instance(root:path,name:"1.20.1",game:path.plus("instances/1.20.1"),base:"1.20.1",loader:.vanilla,loaderVersion:"",java:17,kind:"release",origin:.owned)
        model.scanning = false
        model.catalog = ["1.21.11","1.21.10","1.21.9","1.21.8","1.21.7","1.21.6","1.21.5","1.21.4","1.20.1"].map {
            Release(id:$0,type:"release",date:"2025-12-09",url:"",sha1:"")
        }
        w.ignoresMouseEvents=true
        w.setContentSize(NSSize(width:1080,height:660))
        w.center()
        w.orderBack(nil)
        Task {
            defer {if model.layout.home.leaf.hasPrefix("PCLLF-Preview-") {try? fs.removeItem(at:model.layout.home)}}
            @MainActor func shot(_ label:String,_ page:Screen,_ duration:UInt64 = 380_000_000) async {
                model.screen = page
                try? await Task.sleep(nanoseconds:duration)
                if label=="explore" {
                    for _ in 0..<150 {
                        if let m=MapInteraction.find(w.contentView),MapInteraction.coversView(m) {break}
                        try? await Task.sleep(nanoseconds:100_000_000)
                    }
                }
                guard let v = w.contentView,let rep = v.bitmapImageRepForCachingDisplay(in:v.bounds) else {return}
                v.cacheDisplay(in:v.bounds,to:rep)
                if let bytes = rep.representation(using:.png,properties:[:]) {try? bytes.write(to:output.plus(label+".png"))}
            }
            try? await Task.sleep(nanoseconds:280_000_000)
            let glassCheck=ProcessInfo.processInfo.environment["PCLLF_GLASS_CHECK"]
            if glassCheck=="0" {model.prefs.nativeGlass=false}
            if glassCheck=="1" {
                model.library=[owned,other];model.prefs.selected=owned.id
                model.prefs.loginLegacyName=["Steve"]
                let failures=await GlassInteraction.run(w,model,output,shot)
                fflush(stdout)
                if failures>0 {exit(1)}
                NSApp.terminate(nil)
                return
            }
            if ProcessInfo.processInfo.environment["PCLLF_MAP_CHECK"]=="1" {
                let check=MapInteraction(w,model,output)
                await check.run()
                fflush(stdout)
                if check.failures>0 {exit(1)}
                NSApp.terminate(nil)
                return
            }
            if ProcessInfo.processInfo.environment["PCLLF_INTERACTION_CHECK"]=="1" {
                model.library=[owned,other];model.prefs.selected=owned.id
                model.prefs.loginLegacyName=["TestPlayer"]
                w.ignoresMouseEvents=false
                try? await Task.sleep(nanoseconds:400_000_000)
                var failures=0
                @MainActor func click(_ x:CGFloat,_ y:CGFloat,_ label:String,verify:()->Bool) async {
                    guard let view=w.contentView else {failures+=1;return}
                    let pt=CGPoint(x:x,y:view.bounds.height-y)
                    for kind in [NSEvent.EventType.leftMouseDown,.leftMouseUp] {
                        guard let e=NSEvent.mouseEvent(with:kind,location:pt,modifierFlags:[],timestamp:ProcessInfo.processInfo.systemUptime,
                                                      windowNumber:w.windowNumber,context:nil,eventNumber:0,clickCount:1,pressure:1)
                        else {failures+=1;return}
                        NSApp.postEvent(e,atStart:false)
                    }
                    try? await Task.sleep(nanoseconds:450_000_000)
                    if verify() {print("PASS",label)}
                    else {
                        print("FAILED",label,model.screen.rawValue,model.areaSettings,model.prefs.modern,view.bounds.size)
                        failures+=1;await shot("miss-\(failures)",model.screen)
                    }
                }
                // The logo's native drag strip spans exactly the rail width.
                // Check the laid-out view, not just the selected screen.
                @MainActor func railWidth(_ view:NSView?) -> CGFloat? {
                    guard let view else {return nil}
                    if view is WindowDragRegion.DragView && view.bounds.height<100 {
                        return view.bounds.width
                    }
                    for child in view.subviews {if let width=railWidth(child) {return width}}
                    return nil
                }
                @MainActor func atHome(expanded:Bool) -> Bool {
                    let expected=GlassLayout.value(expanded ? "RailExpandedWidth":"RailCollapsedWidth")
                    let rails=GlassInteraction.surfaces(w.contentView).filter{$0.material == .sidebar}
                    return model.screen == .home && model.prefs.selected==owned.id && railWidth(w.contentView)==expected &&
                        rails.allSatisfy{$0.bounds.width==expected}
                }
                await click(976,24,"toggle light"){model.isLight}
                await click(976,24,"toggle dark"){!model.isLight}
                await click(32,163,"downloads"){model.screen == .download}
                await click(32,217,"favorites"){model.screen == .favorites}
                await click(32,267,"link"){model.screen == .link}
                await click(32,370,"more"){model.screen == .more}
                await click(32,318,"settings"){model.screen == .settings}
                await click(184,270,"download preferences"){model.areaSettings=="ItemDownload"}
                await click(184,375,"personalization"){model.areaSettings=="ItemUI"}
                let verifyGlass = !NSWorkspace.shared.accessibilityDisplayShouldReduceTransparency &&
                    !NSWorkspace.shared.accessibilityDisplayShouldIncreaseContrast
                if verifyGlass {
                    await click(985,497,"disable workbench glass"){!model.prefs.nativeGlass && GlassInteraction.surfaces(w.contentView).isEmpty}
                    await click(985,497,"restore workbench glass"){model.prefs.nativeGlass && GlassInteraction.surfaces(w.contentView).count==3}
                }
                await click(858,225,"choose classic"){!model.prefs.modern}
                if verifyGlass {
                    await click(995,523,"disable classic glass"){!model.prefs.nativeGlass && GlassInteraction.surfaces(w.contentView).isEmpty}
                    await click(995,523,"restore classic glass"){model.prefs.nativeGlass && GlassInteraction.surfaces(w.contentView).count==1}
                }
                await click(386,185,"return to workbench"){model.prefs.modern && model.screen == .settings && model.prefs.selected==owned.id}
                await click(33,111,"home"){model.screen == .home}
                await click(134,599,"instance list"){model.screen == .library}
                await click(33,111,"return home"){model.screen == .home}
                await click(348,599,"instance settings"){model.screen == .instance}
                await click(362,52,"detail back"){model.screen == .home}
                await click(32,546,"expanded rail retains selection"){atHome(expanded:true)}
                await shot("expanded",.home)
                await click(32,546,"collapsed rail retains selection"){atHome(expanded:false)}
                model.prefs.loginLegacyName=["Steve","Alex"]
                model.goToAccount("Offline")
                await shot("deck-before",.account)
                await click(1024,340,"preview account without switching"){model.accountLabel=="Steve"}
                await shot("deck-after",.account)
                await click(700,424,"use the selected test account"){model.accountLabel=="Alex"}
                await click(214,575,"open skin collection"){model.areaAccount=="Skins"}
                @MainActor func waitForBank(cape:Bool) async {
                    for _ in 0..<80 {
                        if !model.skinBusy && model.skinKind==cape && model.skinBank != nil {
                            print("PASS",cape ? "cape bank after deferred tab change":"skin bank visible")
                            return
                        }
                        try? await Task.sleep(nanoseconds:50_000_000)
                    }
                    failures+=1;print("FAILED texture bank",cape)
                }
                await waitForBank(cape:false)
                // Simulate a tab change before the last library request returns.
                model.skinBusy=true
                await click(514,58,"cape tab"){model.areaAccount=="Capes"}
                model.skinBusy=false
                await waitForBank(cape:true)
                await click(457,58,"skin tab"){model.areaAccount=="Skins"}
                await waitForBank(cape:false)
                await click(128,68,"library to accounts"){model.areaAccount=="Offline" && model.screen == .account}
                await click(128,68,"accounts back to home"){model.screen == .home}
                w.setContentSize(NSSize(width:964,height:544))
                try? await Task.sleep(nanoseconds:300_000_000)
                await click(32,370,"compact more"){model.screen == .more}
                await click(32,111,"compact home"){model.screen == .home && model.prefs.selected==owned.id}
                let toggleY=(w.contentView?.bounds.height ?? 544)-111
                await click(32,toggleY,"expand at minimum size"){atHome(expanded:true)}
                model.areaOther="ItemExplorer";model.change(.more)
                for _ in 0..<150 {
                    if let m=MapInteraction.find(w.contentView),MapInteraction.coversView(m) {break}
                    try? await Task.sleep(nanoseconds:100_000_000)
                }
                await shot("expanded-map",.more)
                if let m=MapInteraction.find(w.contentView),MapInteraction.coversView(m),m.visibleRect.size==m.bounds.size,
                   railWidth(w.contentView)==GlassLayout.value("RailExpandedWidth") {
                    print("PASS expanded map fits at minimum size")
                } else {failures+=1;print("FAILED expanded map at minimum size")}
                await click(109,111,"navigate by expanded label"){atHome(expanded:true)}
                await click(96,toggleY,"collapse by label"){atHome(expanded:false)}
                print("Interaction failures",failures)
                fflush(stdout);if failures>0 {exit(1)};NSApp.terminate(nil);return
            }
            if ProcessInfo.processInfo.environment["PCLLF_WORKBENCH_CHECK"]=="1" {
                // Local samples only. No installed profiles, skins or worlds are read.
                let pack=Instance(root:path,name:"Fabulously Optimized",game:owned.game,base:"1.21.11",loader:.fabric,loaderVersion:"0.20.1",java:21,kind:"release",origin:.owned)
                model.prefs.modern=true
                model.library=[pack,other];model.prefs.selected=pack.id
                model.prefs.instanceLogos[pack.id]="Blocks/Grass.png"
                model.prefs.loginLegacyName=["Steve","Alex"]
                let assets=Bundle.main.resourceURL!.plus("Images")
                let worldIcon=try? Data(contentsOf:assets.plus("Blocks/Grass.png"))
                model.recent=World(folder:path.plus("saves/preview"),name:"群山与海",version:"1.21.11",mode:"生存",seed:"12345",
                                   played:Date(timeIntervalSince1970:1766275200),icon:worldIcon,backup:false,readable:true)
                model.prefs.light=false
                await shot("workbench-recent",.home)
                model.prefs.light=true
                await shot("workbench-recent-day",.home)
                model.prefs.light=false
                model.areaAccount="Offline"
                await shot("workbench-offline",.account)
                model.prefs.loginLegacyName=[]
                w.setContentSize(NSSize(width:964,height:544))
                await shot("workbench-add-offline",.account)
                model.areaAccount="Microsoft"
                await shot("workbench-signin",.account)
                model.prefs.loginLegacyName=["Steve","Alex"]
                w.setContentSize(NSSize(width:1080,height:660))
                let steve=assets.plus("Skins/Steve.png")
                do {
                    let bytes=try Data(contentsOf:steve)
                    _=try await CoreBridge.skins(model.layout,player:"Steve",operation:"add",extra:["name":"Steve","png":bytes.base64EncodedString()])
                    if let file=ProcessInfo.processInfo.environment["PCLLF_TEST_SKIN"] {
                        let bytes=try Data(contentsOf:URL(fileURLWithPath:file))
                        let bank=try await CoreBridge.skins(model.layout,player:"Steve",operation:"add",extra:["name":"Alex","png":bytes.base64EncodedString()])
                        if let id=bank.entries.first(where:{$0.name=="Alex"})?.id {
                            _=try await CoreBridge.skins(model.layout,player:"Steve",operation:"model",extra:["id":id,"slim":true])
                            _=try await CoreBridge.skins(model.layout,player:"Steve",operation:"assign",extra:["id":id])
                        }
                    }
                } catch {print("FAILED local texture setup",error);fflush(stdout);exit(1)}
                model.areaAccount="Skins"
                await shot("workbench-skins",.account,1_300_000_000)
                guard !model.skinBusy,(model.skinBank?.entries.count ?? 0)>0 else {print("FAILED texture bank");fflush(stdout);exit(1)}
                model.areaAccount="Capes"
                await shot("workbench-capes",.account,820_000_000)
                model.areaOther="ItemExplorer"
                await shot("explore",.more)
                w.setContentSize(NSSize(width:964,height:544))
                model.areaAccount="Skins";model.prefs.light=true
                await shot("workbench-skins-compact",.account,1_000_000_000)
                let samples=["Steve","Alex","TestPlayer"].enumerated().map{n,p in Identity(id:String(repeating:String(n+1),count:32),name:p)}
                model.prefs.accounts=samples;model.prefs.profile=samples[1].id;model.prefs.loginType=5
                if let file=ProcessInfo.processInfo.environment["PCLLF_TEST_SKIN"],let png=try? Data(contentsOf:URL(fileURLWithPath:file)){
                    model.portraitID=samples[1].id;model.portrait=ProfileSkin.decode(png)
                }
                if let standard=try? Data(contentsOf:steve) {
                    for index in [0,2] {try? ProfileSkin.store(standard,model.layout,samples[index].id)}
                }
                model.areaAccount="Microsoft"
                await shot("workbench-accounts-day",.account,660_000_000)
                model.prefs.light=false
                w.setContentSize(NSSize(width:1190,height:740))
                await shot("workbench-accounts",.account,650_000_000)
                model.areaAccount="Skins"
                await shot("workbench-library",.account,860_000_000)
                do {
                    let url=model.layout.cache.plus("湖心亭.nbt")
                    try MapFixture.schematic(url,pavilion:true)
                    let controller=NSHostingController(rootView:AssetPreview(url:url,schematic:true).environmentObject(model))
                    let sheet=NSWindow(contentViewController:controller)
                    sheet.ignoresMouseEvents=true
                    w.beginSheet(sheet,completionHandler:nil)
                    defer {w.endSheet(sheet)}
                    try await Task.sleep(nanoseconds:1_850_000_000)
                    guard let view=sheet.contentView,let rep=view.bitmapImageRepForCachingDisplay(in:view.bounds) else {throw Issue("sheet")}
                    view.cacheDisplay(in:view.bounds,to:rep)
                    guard let data=rep.representation(using:.png,properties:[:]) else {throw Issue("projection image")}
                    try data.write(to:output.plus("workbench-projection.png"))
                } catch {print("FAILED projection capture",error);fflush(stdout);exit(1)}
                if let wall=ProcessInfo.processInfo.environment["PCLLF_TEST_WALL"] {
                    model.prefs.wallpaper=wall;model.prefs.light=true
                    await shot("workbench-tint",.home,830_000_000)
                }
                print("PASS isolated account, library, map and recent world captures")
                fflush(stdout);NSApp.terminate(nil);return
            }
            let quick=ProcessInfo.processInfo.environment["PCLLF_SHELLS"]=="1"
            model.prefs.modern=true
            await shot("modern-empty",.home)
            model.library=[owned,other];model.prefs.selected=owned.id
            model.prefs.loginLegacyName=["Steve"]
            await shot("modern-night",.home)
            model.prefs.light=true
            await shot("modern-day",.home)
            model.areaSettings="ItemUI"
            await shot("modern-appearance",.settings)
            model.prefs.light=false
            model.areaOther="ItemAbout"
            await shot("modern-about",.more)
            await shot("modern-download",.download)
            model.areaSettings="ItemDownload"
            await shot("modern-system",.settings)
            if !quick {
                await shot("modern-library",.library)
                await shot("modern-instance",.instance)
                model.areaAccount="Microsoft"
                await shot("modern-accounts",.account)
                model.areaSettings="ItemUI"
                await shot("modern-appearance-dark",.settings)
                w.setContentSize(NSSize(width:964,height:544))
                await shot("modern-compact",.home)
            }
            // Supply a non-Steve fixture without authenticating or contacting a skin service.
            if let skin=ProcessInfo.processInfo.environment["PCLLF_TEST_SKIN"],
               let bytes=try? Data(contentsOf:URL(fileURLWithPath:skin)),let portrait=ProfileSkin.decode(bytes) {
                let player=Identity(id:String(repeating:"a",count:32),name:"TestPlayer")
                model.prefs.accounts=[player];model.prefs.profile=player.id;model.prefs.loginType=5
                model.portraitID=player.id;model.portrait=portrait
                await shot("modern-skin",.home)
                model.areaAccount="Microsoft"
                await shot("modern-profile",.account)
                model.prefs.modern=false
                w.setContentSize(NSSize(width:989,height:618))
                await shot("classic-skin",.home)
                model.prefs.accounts=[];model.prefs.profile="";model.prefs.loginType=0
                model.portraitID="";model.portrait=nil
            }
            model.prefs.modern=false;model.screen = .home
            w.setContentSize(NSSize(width:989,height:618))
            model.areaSettings="ItemUI"
            await shot("classic-appearance",.settings)
            await shot("classic-about",.more)
            if quick {NSApp.terminate(nil);return}
            model.areaSettings="ItemLaunch";model.areaOther="ItemHelp"
            model.prefs.loginLegacyName=[];model.library=[];model.prefs.selected=""
            model.previewStartup = true
            await shot("splash",.home,780_000_000)
            model.previewStartup = false
            if ProcessInfo.processInfo.environment["PCLLF_QUICK"]=="1" {
                model.areaAccount = "Skins"
                await shot("skins",.account,1_300_000_000)
                await shot("empty",.home)
                NSApp.terminate(nil)
                return
            }
            await shot("empty",.home)
            model.library = [owned,other]
            model.prefs.selected = owned.id
            await shot("night",.home)
            model.prefs.light = true
            await shot("day",.home)
            model.prefs.light = false
            model.optionsVisible = true
            await shot("options",.home)
            model.optionsVisible = false
            if let resources,let data = try? Data(contentsOf:URL(fileURLWithPath:resources)),let rows = try? await CoreBridge.releases(data) {model.catalog = rows}
            try? owned.game.makeDir()
            try? owned.game.plus(owned.name+".json").writeJSON(["id":owned.name,"pcllfBase":owned.base])
            await shot("library",.library)
            await shot("download",.download)
            model.selectedDownload = model.catalog.first{$0.id == "1.21.10"} ?? model.catalog.first
            await shot("installer",.download)
            if ProcessInfo.processInfo.environment["PCLLF_TEST_FORGE"] != nil {
                model.selectedDownload = model.catalog.first{$0.id == "1.20.1"}
                await shot("forge",.download,1_800_000_000)
            }
            model.selectedDownload = nil
            model.areaDownload = "ItemMod"
            await shot("community",.download)
            await shot("favorites",.favorites)
            await shot("link",.link)
            for (key,label) in [("ItemLaunch","setup"),("ItemJava","java"),("ItemUI","theme"),("ItemUpdate","updates"),("ItemSystem","other-settings"),("ItemPersonal","personal")] {
                model.areaSettings = key
                await shot(label,.settings,label=="setup" ? 1_800_000_000:490_000_000)
            }
            for (key,label) in [("ItemOverall","instance"),("ItemSetup","instance-settings"),("ItemClone","clone"),("ItemKeybindings","keybindings"),("ItemRestorePoints","history"),("ItemSchematics","schematics")] {
                model.areaInstance = key
                await shot(label,.instance,label=="history" ? 2_100_000_000:860_000_000)
            }
            model.areaInstance = "ItemMod"
            await shot("mods",.content)
            model.areaInstance = "ItemSaves"
            try? MapFixture.make(owned.game.plus("saves/test"),modern:false)
            model.worldList = World.list(owned,layout:model.layout,backup:false)
            await shot("worlds",.worlds)
            for (key,label) in [("Offline","offline"),("Microsoft","microsoft"),("Skins","skins")] {
                model.areaAccount = key
                await shot(label,.account,800_000_000)
            }
            for (key,label) in [("ItemTest","tools"),("ItemHelp","help"),("ItemAbout","about"),("ItemExplorer","explore")] {
                model.areaOther = key
                await shot(label,.more,490_000_000)
            }
            w.setContentSize(NSSize(width:964,height:544))
            await shot("compact",.home)
            NSApp.terminate(nil)
        }
    }
}
