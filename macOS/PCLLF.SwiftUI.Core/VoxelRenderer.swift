// SPDX-License-Identifier: MPL-2.0
import AppKit
import Compression
import MetalKit
import simd

struct VoxelScene:Decodable {
    struct Material:Decodable {
        let name,label:String
        let properties:String?
        let textured,modeled:Bool
        let tile:Int
    }
    struct Packet:Decodable {
        let ox,oy,oz,width,height,length,blocks,opaque,translucent,templates,textures,archives:Int
        let limited:Bool
        let faces,geometry,atlas:Data
        let states:[Material]
        var extent:SIMD3<Float> {SIMD3(Float(width),Float(height),Float(length))}
    }
    let mesh:Packet
    let bottom,top,actual,projected,skipped:Int
    var generated,cacheHits:Int?
    var notice:String?
    struct BiomeGrid:Decodable {
        let baseline,n:Int
        let biomes:[String]
        let cells:Data
    }
    var sample:BiomeGrid?
    func generatedBiome(at pick:VoxelPick)->String? {
        guard let grid=sample,(1...44).contains(grid.n),
              bottom<=pick.y,pick.y<=top,
              grid.n*4==mesh.width,grid.n*4==mesh.length,grid.baseline==bottom>>2 else {return nil}
        let x=(pick.x-mesh.ox)>>2,z=(pick.z-mesh.oz)>>2,level=(pick.y>>2)-grid.baseline
        guard (0..<grid.n).contains(x),(0..<grid.n).contains(z),(0..<33).contains(level) else {return nil}
        let offset=2*((level*grid.n+z)*grid.n+x)
        guard offset+2<=grid.cells.count else {return nil}
        let index=grid.cells.withUnsafeBytes {Int(UInt16(littleEndian:$0.loadUnaligned(fromByteOffset:offset,as:UInt16.self)))-1}
        return grid.biomes.indices.contains(index) ? grid.biomes[index]:nil
    }
}

struct VoxelPick:Equatable {
    let x,y,z:Int
    let state:Int
}

struct VoxelPose:Equatable {
    var yaw:Float = -0.64
    var pitch:Float = 0.62
    var zoom:Float = 1
    var pan = SIMD2<Float>.zero
    var orthographic = false
    var light = true
    var top = false
    var selection:VoxelPick?
    var freeEye:SIMD3<Float>?
    mutating func enterFlight(_ extent:SIMD3<Float>) {
        top=false
        orthographic=false
        pitch=0.36
        zoom=1
        let offset=SIMD3<Float>(sin(yaw),0,cos(yaw))*min(extent.x,extent.z)*0.28
        freeEye=SIMD3(extent.x/2,extent.y+7,extent.z/2)+offset
    }
    mutating func fly(_ direction:SIMD3<Float>,extent:SIMD3<Float>) {
        guard var eye=freeEye else {return}
        eye.x += direction.x*cos(yaw)-direction.z*sin(yaw)
        eye.y += direction.y
        eye.z -= direction.x*sin(yaw)+direction.z*cos(yaw)
        freeEye=simd_clamp(eye,SIMD3(0.05,0.05,0.05),SIMD3(extent.x-0.05,extent.y+160,extent.z-0.05))
    }
    func projection(extent:SIMD3<Float>,aspect:Float)->simd_float4x4 {
        let radius=max(1,simd_length(extent)*0.5)
        let a = top ? Float(0):yaw,b = top ? Float.pi/2:pitch
        let back=SIMD3<Float>(sin(a)*cos(b),sin(b),cos(a)*cos(b))
        let right=SIMD3<Float>(cos(a),0,-sin(a))
        let up=simd_cross(back,right)
        let center=extent*0.5+right*pan.x+up*pan.y
        let parallel=orthographic || top
        let fit=radius*1.045/min(1,aspect)
        let focal:Float=1/tan(.pi*0.122)
        let distance=parallel ? 3*radius:fit*sqrt(1+focal*focal)/zoom
        let eye=freeEye ?? (center+back*distance)
        let view=simd_float4x4(columns:(
            SIMD4(right.x,up.x,back.x,0),SIMD4(right.y,up.y,back.y,0),SIMD4(right.z,up.z,back.z,0),
            SIMD4(-simd_dot(right,eye),-simd_dot(up,eye),-simd_dot(back,eye),1)))
        let near=freeEye==nil ? max(0.01,distance-2.1*radius):0.035
        let far=freeEye==nil ? distance+3.5*radius:max(240,8*radius)
        let depth=1/(near-far)
        let projection:simd_float4x4
        if parallel {
            projection=simd_float4x4(columns:(
                SIMD4(zoom/(fit*aspect),0,0,0),SIMD4(0,zoom/fit,0,0),
                SIMD4(0,0,depth,0),SIMD4(0,0,near*depth,1)))
        } else {
            let focal=freeEye==nil ? focal:1.35*zoom
            projection=simd_float4x4(columns:(
                SIMD4(focal/aspect,0,0,0),SIMD4(0,focal,0,0),
                SIMD4(0,0,far*depth,-1),SIMD4(0,0,near*far*depth,0)))
        }
        return projection*view
    }
}

// Metal stores only base geometry and one instance per visible quad. Camera
// changes require a new matrix, never a reparse or a new child process.
final class VoxelRenderer {
    private struct Uniform {
        let projection:simd_float4x4
        let selected:SIMD4<Float>
    }
    private static let shader = #"""
    #include <metal_stdlib>
    using namespace metal;
    struct Uniform {float4x4 projection; float4 selected;};
    struct Out {
        float4 position [[position]];
        float2 uv;
        float4 color;
        uint tile [[flat]];
        uint pick [[flat]];
        float highlight [[flat]];
    };
    vertex Out vertexFace(uint v [[vertex_id]], uint i [[instance_id]],
                          const device uint4 *faces [[buffer(0)]],
                          const device float4 *quads [[buffer(1)]],
                          constant Uniform &frame [[buffer(2)]]) {
        constexpr uint order[6]={0,1,2,0,2,3};
        uint corner=order[v];
        uint4 packed=faces[i];
        uint q=(packed.y >> 16)*6;
        float4 point=quads[q+corner],surface=quads[q+5];
        float3 cell=float3(packed.x & 65535u,packed.x >> 16,packed.y & 65535u);
        float4 color=float4((packed.z>>16)&255u,(packed.z>>8)&255u,packed.z&255u,packed.z>>24)/255.f;
        float3 sun=normalize(float3(-0.48f,0.83f,0.36f));
        float occlusion=float((packed.w >> (16+corner*4))&15u)/15.f;
        float directional=0.69f+0.35f*max(dot(surface.xyz,sun),0.f);
        bool glowing=uint(surface.w)>=2048;
        color.rgb *= glowing ? 1.18f : frame.selected.w>0.5f ? directional*occlusion : 0.78f+0.21f*abs(surface.y);
        Out out;
        out.position=frame.projection*float4(cell+point.xyz,1.f);
        out.uv=float2(point.w,quads[q+4][corner]);
        out.tile=uint(surface.w)&2047;
        out.pick=i+1;
        out.highlight=all(cell==frame.selected.xyz) ? 1.f:0.f;
        out.color=color;
        return out;
    }
    struct Fragment {float4 color [[color(0)]]; uint id [[color(1)]];};
    fragment Fragment fragmentFace(Out in [[stage_in]],texture2d_array<float> tiles [[texture(0)]]) {
        constexpr sampler pixel(filter::nearest,address::clamp_to_edge);
        float4 sample=tiles.sample(pixel,in.uv,in.tile)*in.color;
        if(sample.a<0.055f) discard_fragment();
        Fragment output;
        output.color=float4(mix(sample.rgb,float3(1.0f,0.78f,0.24f),0.48f*in.highlight),sample.a);
        output.id=in.pick;
        return output;
    }
    """#

    let scene:VoxelScene
    let device:MTLDevice
    private let queue:MTLCommandQueue
    private let pipeline:MTLRenderPipelineState
    private let depthState:MTLDepthStencilState
    private let instances,templates:MTLBuffer
    private let atlas:MTLTexture
    private var hitBuffer:MTLTexture?
    private var depthBuffer:MTLTexture?
    private var last:MTLCommandBuffer?
    private static let invalid=WorkbenchError("场景的几何或材质数据无效。")
    private static let unavailable=WorkbenchError("无法初始化 Metal 预览。")

    init(_ scene:VoxelScene) throws {
        self.scene=scene
        let packet=scene.mesh
        guard let gpu=MTLCreateSystemDefaultDevice(),let command=gpu.makeCommandQueue() else {throw Self.unavailable}
        device=gpu;queue=command
        guard (0...1_600_000).contains(packet.opaque),(0...1_600_000).contains(packet.translucent),
              (1...1_600_000).contains(packet.opaque+packet.translucent),
              (1...65535).contains(packet.templates),(1...2048).contains(packet.textures),
              packet.atlas.count==packet.textures*1024,packet.geometry.count==packet.templates*96,
              (1...16_384).contains(packet.states.count),
              [packet.width,packet.height,packet.length].allSatisfy({(1...65_536).contains($0)}) else {throw Self.invalid}
        let length=(packet.opaque+packet.translucent)*16
        guard let buffer=gpu.makeBuffer(length:length,options:.storageModeShared),
              packet.faces.withUnsafeBytes({ bytes -> Bool in
                  guard let source=bytes.baseAddress else {return false}
                  return compression_decode_buffer(buffer.contents().assumingMemoryBound(to:UInt8.self),length,
                      source.assumingMemoryBound(to:UInt8.self),bytes.count,nil,COMPRESSION_ZLIB)==length
              }),
              let shapes=packet.geometry.withUnsafeBytes({gpu.makeBuffer(bytes:$0.baseAddress!,length:$0.count,options:.storageModeShared)})
        else {throw Self.invalid}
        // Bounds checks precede GPU submission, including template and sprite
        // indices used for indirect buffer reads in the vertex function.
        let faces=buffer.contents().assumingMemoryBound(to:SIMD4<UInt32>.self)
        for i in 0..<(length/16) {
            let entry=faces[i]
            guard (entry.y>>16)<packet.templates,(entry.w&65535)<packet.states.count else {throw Self.invalid}
        }
        let definitions=shapes.contents().assumingMemoryBound(to:Float.self)
        for i in 0..<packet.templates {
            let value=definitions[24*i+23]
            guard value.isFinite,value>=0,value<4096,(Int(value)&2047)<packet.textures else {throw Self.invalid}
        }
        instances=buffer;templates=shapes
        let pixels=MTLTextureDescriptor.texture2DDescriptor(pixelFormat:.bgra8Unorm,width:16,height:16,mipmapped:false)
        pixels.textureType = .type2DArray
        pixels.arrayLength=packet.textures
        pixels.storageMode = .shared
        pixels.usage = [.shaderRead]
        guard let tiles=gpu.makeTexture(descriptor:pixels) else {throw Self.unavailable}
        packet.atlas.withUnsafeBytes {bytes in
            for index in 0..<packet.textures {
                tiles.replace(region:MTLRegionMake2D(0,0,16,16),mipmapLevel:0,slice:index,
                    withBytes:bytes.baseAddress!.advanced(by:index*1024),bytesPerRow:64,bytesPerImage:1024)
            }
        }
        atlas=tiles
        let library=try gpu.makeLibrary(source:Self.shader,options:nil)
        let descriptor=MTLRenderPipelineDescriptor()
        descriptor.vertexFunction=library.makeFunction(name:"vertexFace")
        descriptor.fragmentFunction=library.makeFunction(name:"fragmentFace")
        descriptor.colorAttachments[0].pixelFormat = .bgra8Unorm
        descriptor.colorAttachments[0].isBlendingEnabled=true
        descriptor.colorAttachments[0].sourceRGBBlendFactor = .sourceAlpha
        descriptor.colorAttachments[0].destinationRGBBlendFactor = .oneMinusSourceAlpha
        descriptor.colorAttachments[0].sourceAlphaBlendFactor = .one
        descriptor.colorAttachments[0].destinationAlphaBlendFactor = .oneMinusSourceAlpha
        descriptor.colorAttachments[1].pixelFormat = .r32Uint
        descriptor.depthAttachmentPixelFormat = .depth32Float
        pipeline=try gpu.makeRenderPipelineState(descriptor:descriptor)
        let depth=MTLDepthStencilDescriptor()
        depth.depthCompareFunction = .lessEqual
        depth.isDepthWriteEnabled=true
        guard let compare=gpu.makeDepthStencilState(descriptor:depth) else {throw Self.unavailable}
        depthState=compare
    }

    private func texture(_ width:Int,_ height:Int,_ format:MTLPixelFormat)->MTLTexture? {
        let d=MTLTextureDescriptor.texture2DDescriptor(pixelFormat:format,width:width,height:height,mipmapped:false)
        d.storageMode = format == .depth32Float ? .private:.shared
        d.usage = .renderTarget
        return device.makeTexture(descriptor:d)
    }

    @discardableResult
    func render(_ destination:MTLTexture,pose:VoxelPose,present:CAMetalDrawable?=nil) throws -> MTLCommandBuffer {
        let width=destination.width,height=destination.height,mesh=scene.mesh
        guard width>0,height>0,width<=8192,height<=8192,width*height<=16_777_216 else {throw Self.invalid}
        if hitBuffer?.width != width || hitBuffer?.height != height {
            hitBuffer=texture(width,height,.r32Uint)
            depthBuffer=texture(width,height,.depth32Float)
        }
        guard let picks=hitBuffer,let depths=depthBuffer,let command=queue.makeCommandBuffer() else {throw Self.unavailable}
        let pass=MTLRenderPassDescriptor()
        pass.colorAttachments[0].texture=destination
        pass.colorAttachments[0].loadAction = .clear
        pass.colorAttachments[0].storeAction = .store
        pass.colorAttachments[0].clearColor=MTLClearColor(red:0.079,green:0.115,blue:0.169,alpha:1)
        pass.colorAttachments[1].texture=picks
        pass.colorAttachments[1].loadAction = .clear
        pass.colorAttachments[1].storeAction = .store
        pass.colorAttachments[1].clearColor=MTLClearColor(red:0,green:0,blue:0,alpha:0)
        pass.depthAttachment.texture=depths
        pass.depthAttachment.loadAction = .clear
        pass.depthAttachment.storeAction = .dontCare
        pass.depthAttachment.clearDepth=1
        guard let encoder=command.makeRenderCommandEncoder(descriptor:pass) else {throw Self.unavailable}
        let p=pose.selection
        var uniform=Uniform(projection:pose.projection(extent:mesh.extent,aspect:Float(width)/Float(height)),
            selected:SIMD4(Float((p?.x ?? (mesh.ox-1))-mesh.ox),Float((p?.y ?? (mesh.oy-1))-mesh.oy),
                           Float((p?.z ?? (mesh.oz-1))-mesh.oz),pose.light ? 1:0))
        encoder.setRenderPipelineState(pipeline)
        encoder.setDepthStencilState(depthState)
        encoder.setVertexBuffer(instances,offset:0,index:0)
        encoder.setVertexBuffer(templates,offset:0,index:1)
        encoder.setVertexBytes(&uniform,length:MemoryLayout<Uniform>.stride,index:2)
        encoder.setFragmentTexture(atlas,index:0)
        encoder.setCullMode(.none)
        encoder.drawPrimitives(type:.triangle,vertexStart:0,vertexCount:6,instanceCount:mesh.opaque+mesh.translucent)
        encoder.endEncoding()
        if let present {command.present(present)}
        command.commit()
        last=command
        return command
    }

    func pick(u:Double,v:Double)->VoxelPick? {
        guard let texture=hitBuffer,(0..<1).contains(u),(0..<1).contains(v) else {return nil}
        last?.waitUntilCompleted()
        var value:UInt32=0
        let rect=MTLRegionMake2D(Int(Double(texture.width)*u),Int(Double(texture.height)*v),1,1)
        texture.getBytes(&value,bytesPerRow:4,from:rect,mipmapLevel:0)
        let mesh=scene.mesh
        guard value>0,Int(value)<=mesh.opaque+mesh.translucent else {return nil}
        let record=instances.contents().assumingMemoryBound(to:SIMD4<UInt32>.self)[Int(value)-1]
        return VoxelPick(x:Int(record.x&65535)+mesh.ox,y:Int(record.x>>16)+mesh.oy,
                         z:Int(record.y&65535)+mesh.oz,state:Int(record.w&65535))
    }

    func snapshot(_ pose:VoxelPose,width:Int=1600,height:Int=1000,retainPicking:Bool=false) throws -> CGImage {
        guard width>0,height>0,width<=4096,height<=4096,let output=texture(width,height,.bgra8Unorm) else {throw Self.invalid}
        let previous=(hitBuffer,depthBuffer,last)
        defer {if !retainPicking {(hitBuffer,depthBuffer,last)=previous}}
        let command=try render(output,pose:pose)
        command.waitUntilCompleted()
        guard command.status == .completed else {throw Self.unavailable}
        var data=Data(count:width*height*4)
        data.withUnsafeMutableBytes {pixels in
            output.getBytes(pixels.baseAddress!,bytesPerRow:width*4,from:MTLRegionMake2D(0,0,width,height),mipmapLevel:0)
        }
        guard let image=MapRaster.bitmap(data,width:width,height:height) else {throw Self.invalid}
        return image
    }
}
