// SPDX-License-Identifier: MPL-2.0
import MetalKit
import UniformTypeIdentifiers

@MainActor enum VoxelSceneChecks {
    static func render(_ scene:VoxelScene,output:URL?=nil) throws {
        let gpu=try VoxelRenderer(scene)
        let variant=VoxelPose(yaw:1.12,pitch:0.44,zoom:1.05)
        let frame=try gpu.snapshot(variant,width:720,height:460)
        guard let data=frame.dataProvider?.data else {throw WorkbenchError("无法读取 GPU 离屏图像。")}
        let colors=Set((data as Data).withUnsafeBytes{Array($0.bindMemory(to:UInt32.self))})
        guard colors.count>1 else {throw WorkbenchError("三维场景没有绘制可见面。")}
        if let output {
            guard let destination=CGImageDestinationCreateWithURL(output as CFURL,UTType.png.identifier as CFString,1,nil) else {
                throw WorkbenchError("无法创建场景验收图。")
            }
            CGImageDestinationAddImage(destination,frame,nil)
            guard CGImageDestinationFinalize(destination) else {throw WorkbenchError("场景验收图写入失败。")}
        }
        let desc=MTLTextureDescriptor.texture2DDescriptor(pixelFormat:.bgra8Unorm,width:384,height:256,mipmapped:false)
        desc.usage = .renderTarget
        guard let target=gpu.device.makeTexture(descriptor:desc) else {throw WorkbenchError("无法创建测试渲染目标。")}
        let command=try gpu.render(target,pose:VoxelPose(top:true))
        command.waitUntilCompleted()
        guard command.status == .completed else {throw WorkbenchError("GPU 渲染命令执行失败。")}
        for y in stride(from:0.04,through:0.96,by:0.04) {
            for x in stride(from:0.04,through:0.96,by:0.04) {
                if let id=gpu.pick(u:x,v:y) {
                    let mesh=scene.mesh
                    guard mesh.states.indices.contains(id.state),
                          (mesh.ox..<(mesh.ox+mesh.width)).contains(id.x),
                          (mesh.oy..<(mesh.oy+mesh.height)).contains(id.y),
                          (mesh.oz..<(mesh.oz+mesh.length)).contains(id.z) else {throw WorkbenchError("拾取坐标越界。")}
                    return
                }
            }
        }
        throw WorkbenchError("GPU 拾取缓冲区为空。")
    }

    static func schematic(_ request:Parameters,instance:URL,out:URL) async throws {
        let fm=FileManager.default
        func archive(_ files:[String:Data],to destination:URL) throws {
            let stage=instance.appendingPathComponent("mock-assets-"+UUID().uuidString)
            try fm.createDirectory(at:stage,withIntermediateDirectories:true)
            defer {try? fm.removeItem(at:stage)}
            try fm.createDirectory(at:destination.deletingLastPathComponent(),withIntermediateDirectories:true)
            for (name,data) in files {
                let path=stage.appendingPathComponent(name)
                try fm.createDirectory(at:path.deletingLastPathComponent(),withIntermediateDirectories:true)
                try data.write(to:path)
            }
            let tool=Process()
            tool.executableURL=URL(fileURLWithPath:"/usr/bin/zip")
            tool.currentDirectoryURL=stage
            tool.arguments=["-q","-X","-r",destination.path,"assets"]
            try tool.run()
            tool.waitUntilExit()
            guard tool.terminationStatus==0 else {throw WorkbenchError("创建测试材质包失败。")}
        }
        // These ZIPs consist of only JSON and PNG fixtures. The texture reference
        // crosses namespaces and the concrete model inherits its parent geometry.
        let p="assets/minecraft/"
        try archive([
            p+"blockstates/oak_stairs.json":Data(#"{"variants":{"facing=east":{"model":"block/test","y":90,"uvlock":true},"facing=west":{"model":"block/test","y":270}}}"#.utf8),
            p+"models/block/test.json":Data(#"{"parent":"block/piece","textures":{"surface":"example:block/pattern"}}"#.utf8),
            p+"models/block/piece.json":Data(##"{"elements":[{"from":[0,0,0],"to":[16,8,16],"faces":{"up":{"texture":"#surface"},"down":{"texture":"#surface"}}},{"from":[0,8,0],"to":[16,16,8],"faces":{"up":{"texture":"#surface"},"south":{"texture":"#surface"}}}]}"##.utf8),
            p+"lang/zh_cn.json":Data(#"{"block.minecraft.oak_stairs":"测试楼梯"}"#.utf8)
        ],to:instance.appendingPathComponent("Local.jar"))
        try archive(["assets/example/textures/block/pattern.png":try Data(contentsOf:Package.resources.appendingPathComponent("Steve.png"))],
                    to:instance.appendingPathComponent("mods/test.jar"))
        var input=request
        input["action"]="scene"
        let full:VoxelScene=try await Core.call(.schematicPreview,input)
        let stairs=full.mesh.states.filter{$0.name=="minecraft:oak_stairs"}
        let index=SchematicMaterialRow.index(full.mesh.states)
        try WorkbenchTests.require(SchematicMaterialRow.missing(index["minecraft:stone"],textures:true) &&
            !SchematicMaterialRow.missing(index["minecraft:oak_stairs"],textures:true) &&
            !SchematicMaterialRow.missing(index["minecraft:stone"],textures:false),
            "材料行标出缺少的贴图，关闭材质时不误报")
        guard full.mesh.archives==2,full.mesh.textures>=2,stairs.count==2,
              Set(stairs.compactMap(\.properties)) == ["facing=east","facing=west"],
              stairs.allSatisfy({$0.modeled && $0.textured && $0.tile>0 && $0.label=="测试楼梯"}),
              full.mesh.blocks==6 else {throw WorkbenchError("跨命名空间材质、模型继承或朝向解析失败。")}
        try render(full,output:out.appendingPathComponent("schematic-metal.png"))
        input["firstLayer"]=full.bottom;input["lastLayer"]=full.bottom
        let layer:VoxelScene=try await Core.call(.schematicPreview,input)
        guard layer.mesh.height==1,layer.mesh.blocks==2 else {throw WorkbenchError("投影单层切片不准确。")}
        input["textures"]=false
        let colors:VoxelScene=try await Core.call(.schematicPreview,input)
        guard colors.mesh.archives==0,colors.mesh.textures==1 else {throw WorkbenchError("关闭材质后仍在读取 JAR。")}
        print("PASS Metal render, pixel picking, PNG, inherited oriented geometry, client and mod textures, single layer and fallback")
    }
}
