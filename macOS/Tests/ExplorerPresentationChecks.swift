// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import UniformTypeIdentifiers

@MainActor enum ExplorerPresentationChecks {
    private static func mount<V:View>(_ value:V)->(WorkbenchWindow,NSView) {
        let style=WorkbenchStyle(dark:true,glass:false,motion:false,strength:1)
        let host=NSHostingView(rootView:value.environment(\.workbench,style).environment(\.colorScheme,.dark))
        let requested=host.fittingSize
        let x=(NSScreen.screens.map(\.frame.minX).min() ?? 0)-requested.width-128
        let window=WorkbenchWindow(frame:.init(origin:.init(x:x,y:0),size:requested))
        window.contentView=host
        window.setContentSize(requested)
        window.orderBack(nil)
        window.layoutIfNeeded()
        return (window,host)
    }

    private static func capture(_ name:String,view:NSView,out:URL,attempts:Int=400,waiting:@MainActor ()->Bool) async throws {
        for _ in 0..<attempts {
            view.window?.layoutIfNeeded()
            view.layoutSubtreeIfNeeded()
            if waiting() {break}
            try await Task.sleep(for:.milliseconds(50))
        }
        guard waiting() else {throw WorkbenchError("等待地图或投影渲染超时 · "+name)}
        try await Task.sleep(for:.milliseconds(520))
        view.window?.layoutIfNeeded()
        view.layoutSubtreeIfNeeded()
        guard let bitmap=view.bitmapImageRepForCachingDisplay(in:view.bounds) else {throw WorkbenchError("无法读取地图窗口")}
        view.cacheDisplay(in:view.bounds,to:bitmap)
        guard let png=bitmap.representation(using:.png,properties:[:]),png.count>12000 else {
            throw WorkbenchError("地图或投影窗口为空 · "+name)
        }
        try png.write(to:out.appendingPathComponent(name+".png"),options:.atomic)
    }

    static func run(bridge:SchematicModel,input:Parameters,out:URL) async throws {
        let previews=out.appendingPathComponent("Previews")
        try FileManager.default.createDirectory(at:previews,withIntermediateDirectories:true)
        let demo=WorldExplorerModel(ExplorerInput(seed:"12345",version:"1.21.4",storage:out))
        let viewport=VoxelViewportState()
        let (map,view)=mount(WorldExplorerSheet(observing:demo,viewport:viewport))
        defer {map.orderOut(nil);map.contentView=nil}
        try await capture("world-explorer",view:view,out:previews){demo.info != nil && demo.raster != nil && !demo.busy}
        let original=demo.camera
        demo.labels=true
        demo.camera.borders=true
        demo.camera.slime=true
        demo.camera.center(-1408,-1264)
        demo.camera.zoom=0
        try await capture("world-explorer-layers",view:view,out:previews){
            guard let raster=demo.raster else {return false}
            return raster.step==1 && raster.left == -1408-raster.width/2 && !demo.busy
        }
        guard let snapshot=ExplorerExport.snapshot(demo),snapshot.width==1408,snapshot.height==960 else {
            throw WorkbenchError("地图导出画布尺寸有误")
        }
        let destination=previews.appendingPathComponent("world-map-export.png")
        guard let sink=CGImageDestinationCreateWithURL(destination as CFURL,UTType.png.identifier as CFString,1,nil)
        else {throw WorkbenchError("无法创建地图导出图像")}
        CGImageDestinationAddImage(sink,snapshot,nil)
        guard CGImageDestinationFinalize(sink) else {throw WorkbenchError("地图 PNG 导出失败")}
        demo.camera=original
        demo.mode=1
        try await capture("world-explorer-3d",view:view,out:previews){viewport.renderer != nil && !viewport.loading}
        guard let gpu=viewport.renderer else {throw WorkbenchError("缺少三维场景")}
        var pose=viewport.pose
        pose.enterFlight(gpu.scene.mesh.extent)
        let eye=pose.freeEye
        pose.fly(.init(1,2,-1),extent:gpu.scene.mesh.extent)
        guard pose.freeEye != eye else {throw WorkbenchError("自由飞行没有移动相机")}
        let mode=try gpu.snapshot(pose,width:420,height:280)
        guard mode.width==420 else {throw WorkbenchError("自由飞行视图渲染失败")}
        map.orderOut(nil)
        let scene=VoxelViewportState()
        await scene.load(.schematicPreview,input:input)
        guard scene.renderer?.scene.mesh.blocks==bridge.count else {
            throw WorkbenchError(scene.failure ?? "完整投影与读取的方块数量不一致。")
        }
        let (panel,content)=mount(SchematicInspector(model:bridge,state:scene,cut:.constant(nil),single:.constant(false),dismiss:{}))
        defer {panel.orderOut(nil);panel.contentView=nil}
        try await capture("schematic-inspector",view:content,out:previews){!scene.loading && scene.renderer != nil}
        scene.pose.top=true
        try await capture("schematic-inspector-top",view:content,out:previews){scene.pose.top}
        print("PASS actual world explorer, map layers, export, Metal orbit, flight, full schematic and top-view windows")
        panel.orderOut(nil)
        if let root=ProcessInfo.processInfo.environment["PCLLF_TEST_WORLDGEN_26_3"],root.hasPrefix("/") {
            try await vanilla(root:root,storage:out,previews:previews)
        }
    }

    // This opt-in check takes an isolated game directory populated only with
    // verified 26.3 inputs. It never downloads or authenticates a test account.
    static func vanilla(root:String,storage:URL,previews:URL) async throws {
        let source=ExplorerInput(seed:"12345",version:"26.3",storage:storage,assets:["root":root,"id":"26.3"])
        let demo=WorldExplorerModel(source)
        let state=VoxelViewportState()
        state.exact=true
        state.radius=2
        state.depth=48
        let (window,view)=mount(WorldExplorerSheet(observing:demo,viewport:state))
        defer {window.orderOut(nil);window.contentView=nil}
        for _ in 0..<120 {
            if demo.info != nil || demo.problem != nil {break}
            try await Task.sleep(for:.milliseconds(50))
        }
        guard demo.info?.exactJava==25 else {throw WorkbenchError(demo.problem ?? "缺少原版生成清单。")}
        demo.camera.center(96,-32)
        demo.mode=1
        try await capture("world-explorer-vanilla",view:view,out:previews,attempts:2600) {
            !state.loading && (state.renderer != nil || state.failure != nil)
        }
        guard let gpu=state.renderer,gpu.scene.generated==25,gpu.scene.projected==0,gpu.scene.actual==0,
              gpu.scene.mesh.archives==1,gpu.scene.mesh.textures>8,gpu.scene.sample?.n==20 else {
            throw WorkbenchError(state.failure ?? state.vanilla?.message ?? "未能从原版客户端生成完整的区块。")
        }
        _=try gpu.snapshot(state.pose,width:920,height:580,retainPicking:true)
        guard let pick=gpu.pick(u:0.5,v:0.5),let biome=gpu.scene.generatedBiome(at:pick),
              biome.hasPrefix("minecraft:") else {throw WorkbenchError("无法读取游戏生成的方块和群系。")}
        demo.inspect(pick,in:gpu.scene)
        guard demo.probe?.generated==true,demo.probe?.height==pick.y,demo.probe?.biome==biome,
              demo.probe?.block==gpu.scene.mesh.states[pick.state].name else {
            throw WorkbenchError("原版区块的拾取结果与渲染内容不符。")
        }
        state.pose.selection=pick
        try await capture("world-explorer-vanilla-pick",view:view,out:previews){demo.probe?.generated==true}
        state.pose.enterFlight(gpu.scene.mesh.extent)
        try await capture("world-explorer-vanilla-flight",view:view,out:previews){state.pose.freeEye != nil}
        state.reload += 1
        for _ in 0..<400 {
            if let next=state.renderer,next !== gpu,!state.loading {break}
            try await Task.sleep(for:.milliseconds(50))
        }
        guard let cached=state.renderer,cached !== gpu,cached.scene.generated==25,cached.scene.cacheHits==25 else {
            throw WorkbenchError("原版区块缓存未命中。")
        }
        print("PASS verified 26.3 vanilla 25/25 full chunks, actual block and biome picking, camera flight, 25 cache hits")
    }
}
