// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Numerics;
using PCLLF.WorldPreview.Core;

namespace PCLLF.Mac.Rendering;

internal readonly record struct GridCell(int X,int Y,int Z) {
    public static GridCell operator +(GridCell a,GridCell b)=>new(a.X+b.X,a.Y+b.Y,a.Z+b.Z);
}

internal sealed record SceneState(string name,string label,string? properties,bool textured,bool modeled,int tile);
internal sealed record ScenePacket(int ox,int oy,int oz,int width,int height,int length,int blocks,int opaque,int translucent,
    int templates,int textures,byte[] faces,byte[] geometry,byte[] atlas,SceneState[] states,bool limited,int archives);

// Each visible face is one 16-byte instance. Unique, transformed model quads
// store four positions, four UV pairs and a normal exactly once. Textures are
// 16×16 BGRA slices, so transparent edges cannot bleed into the next sprite.
internal sealed class VoxelMesh : IDisposable {
    private sealed record Face(ushort Index,GridCell Neighbor,uint Color,bool Tint,bool Translucent,int Corners);
    private sealed record Material(int Index,WorldBlock State,bool Solid,Face[] Faces);
    private sealed record Tile(int Index,bool Transparent,bool Cutout);
    private static readonly GridCell[] Directions = [new(-1,0,0),new(1,0,0),new(0,-1,0),new(0,1,0),new(0,0,-1),new(0,0,1)];
    private static readonly string[] Sides=["west","east","down","up","north","south"];
    private readonly ClientAssets assets;
    private readonly BlockModelLoader models;
    private readonly CancellationToken token;
    private readonly Dictionary<WorldBlock,Material> materials=[];
    private readonly Dictionary<string,Tile?> textureKeys=new(StringComparer.Ordinal);
    private readonly List<SceneState> palette=[];
    private readonly MemoryStream solid=new(),alpha=new(),geometry=new(),atlas=new();
    private readonly BinaryWriter solidWriter,alphaWriter,templateWriter;
    private readonly GridCell origin,extent;
    private readonly Func<int,int,int,WorldBlock> at;
    private readonly bool lighting;
    private int visible,blocks;
    private bool limited;

    internal VoxelMesh(ClientAssets assets,GridCell origin,GridCell extent,
        Func<int,int,int,WorldBlock> at,bool lighting,CancellationToken token) {
        if (extent.X is <1 or >65536 || extent.Y is <1 or >65536 || extent.Z is <1 or >65536)
            throw new IOException("场景尺寸超出范围，请缩小预览范围。");
        this.assets=assets;this.origin=origin;this.extent=extent;this.at=at;this.lighting=lighting;this.token=token;
        models=new(assets);
        solidWriter=new(solid);alphaWriter=new(alpha);templateWriter=new(geometry);
        var blank = new byte[1024];
        Array.Fill(blank,(byte)255);
        atlas.Write(blank);
    }

    private Tile? Texture(string key) {
        if (string.IsNullOrWhiteSpace(key)) return null;
        if (textureKeys.TryGetValue(key,out var old)) return old;
        if (atlas.Length>=2048*1024) {limited=true;return null;}
        var pixels=BlockTexture.Read(assets.Texture(key));
        if (pixels==null) return textureKeys[key]=null;
        bool clear=false,cutout=false;
        for (int i=3;i<pixels.Length;i+=4) {
            if (pixels[i] is >8 and <247) clear=true;
            if (pixels[i]<=8) cutout=true;
        }
        var tile=new Tile((int)(atlas.Length/1024),clear,cutout);
        atlas.Write(pixels);
        return textureKeys[key]=tile;
    }

    private static uint Tint(WorldBlock block,string biome) {
        string climate=BiomeKey.Short(biome);
        if (block.Water) return climate switch {
            "swamp" or "mangrove_swamp"=>0x687c67,"warm_ocean"=>0x43d5ee,"cold_ocean"=>0x3d57d6,_=>0x467ad5
        };
        bool leaves=block.Name.EndsWith("_leaves",StringComparison.Ordinal);
        return climate switch {
            "badlands" or "desert" or "savanna"=>leaves ? 0x9e9549u:0xbfb755u,
            "swamp" or "mangrove_swamp"=>0x6a7039u,
            "taiga" or "snowy_taiga" or "snowy_plains"=>leaves ? 0x609a73u:0x84aa84u,
            "jungle" or "bamboo_jungle"=>leaves ? 0x31b70cu:0x59c93cu,
            _=>leaves ? 0x5b9e38u:0x87bd58u
        };
    }

    private Material Resolve(WorldBlock block) {
        if (materials.TryGetValue(block,out var value)) return value;
        token.ThrowIfCancellationRequested();
        if (materials.Count>=16384 || block.Name.Length>512 || block.Properties?.Length>8192)
            throw new IOException("场景的方块状态数量或属性长度超过预览上限。");
        string id=ClientAssets.NormalizeBlockId(block.Name);
        BlockModel? model=models.Get(block.Name,block.Properties);
        bool fluid=block.Water || id=="lava";
        bool glow=id is "lava" or "glowstone" or "sea_lantern" or "torch" or "lantern" or "shroomlight" ||
            block.Properties?.Contains("lit=true",StringComparison.Ordinal)==true;
        bool translucent=id.Contains("glass",StringComparison.Ordinal) || id is "ice" or "slime_block" || block.Water;
        bool leaves=id.EndsWith("_leaves",StringComparison.Ordinal);
        bool solid=!fluid && !translucent && !leaves && (model?.IsFullCube ?? true);
        string texture=ClientAssets.WithNamespace(ClientAssets.SplitId(id).Namespace,"block/"+ClientAssets.SplitId(id).Path);
        if (block.Water) texture="block/water_still";
        else if (id=="lava") texture="block/lava_still";
        uint rgb=BlockColors.Get(id);
        bool textured=false;
        int thumbnail=0;
        List<Face> faces=[];
        if (id is "barrier" or "structure_void" or "light") solid=false;
        else if (!fluid && model is {Quads.Count:>0}) {
            foreach (var quad in model.Quads)
                Add(quad.P0,quad.P1,quad.P2,quad.P3,quad.Uv,quad.Texture,Array.IndexOf(Sides,quad.Cull),quad.Tinted);
        } else if (model is {UseFastPath:true} && !fluid) {
            Box(0,0,0,1,1,1,model.TopTexture,model.BottomTexture,model.SideTexture);
        } else {
            string props=block.Properties ?? "";
            bool upper=props.Contains("half=top",StringComparison.Ordinal) || props.Contains("type=top",StringComparison.Ordinal);
            if (id.EndsWith("_stairs",StringComparison.Ordinal)) {
                solid=false;
                string baseTexture=texture.Replace("_stairs","",StringComparison.Ordinal);
                Box(0,upper ? 0.5:0,0,1,upper ? 1:0.5,1,baseTexture,baseTexture,baseTexture);
                double x0=props.Contains("facing=east") ? 0.5:0,x1=props.Contains("facing=west") ? 0.5:1;
                double z0=props.Contains("facing=south") ? 0.5:0,z1=props.Contains("facing=north") ? 0.5:1;
                Box(x0,upper ? 0:0.5,z0,x1,upper ? 0.5:1,z1,baseTexture,baseTexture,baseTexture);
            } else if (id.EndsWith("_slab",StringComparison.Ordinal) && !props.Contains("type=double")) {
                solid=false;
                texture=texture.Replace("_slab","",StringComparison.Ordinal);
                Box(0,upper ? 0.5:0,0,1,upper ? 1:0.5,1,texture,texture,texture);
            } else if (id=="grass_block") {
                bool old=Texture("block/grass_block_top")==null && Texture("block/grass_top")!=null;
                Box(0,0,0,1,1,1,old ? "block/grass_top":"block/grass_block_top","block/dirt",old ? "block/grass_side":"block/grass_block_side");
            } else {
                string end=id.EndsWith("_log",StringComparison.Ordinal) ? texture+"_top":texture;
                Box(0,0,0,1,fluid ? 0.92:1,1,end,end,texture);
            }
        }
        int index=palette.Count;
        palette.Add(new(block.Name,assets.Label(block.Name) ?? id,block.Properties,textured,model!=null,thumbnail));
        value=new(index,block,solid,faces.ToArray());
        materials.Add(block,value);
        return value;

        void Add(ModelPoint a,ModelPoint b,ModelPoint c,ModelPoint d,ModelUv[] uv,string key,int side,bool tint) {
            if (geometry.Length/96>=65535) throw new IOException("场景的模型面过多，请缩小预览范围。");
            Vector3 normal=Vector3.Cross(b.Vector-a.Vector,c.Vector-a.Vector);
            if (normal.LengthSquared()<1e-12f || !float.IsFinite(normal.LengthSquared())) return;
            normal=Vector3.Normalize(normal);
            var tile=Texture(key);
            if (tile!=null) {
                textured=true;
                if (thumbnail==0 || side==3) thumbnail=tile.Index;
            }
            bool glass=translucent || tile?.Transparent==true;
            if (glass || tile?.Cutout==true) solid=false;
            // An overlay on a grass side has the same plane as dirt. Move it
            // a fraction outward to retain the tinted fringe under depth test.
            double nudge=key.EndsWith("_overlay",StringComparison.Ordinal) ? 0.0007:0;
            var template=(ushort)(geometry.Length/96);
            static float Checked(double v) => double.IsFinite(v) && Math.Abs(v)<1024 ? (float)v:
                throw new InvalidDataException("方块模型的坐标或 UV 无效。");
            void Vertex(ModelPoint p,int i) {
                templateWriter.Write(Checked(p.X+normal.X*nudge));
                templateWriter.Write(Checked(p.Y+normal.Y*nudge));
                templateWriter.Write(Checked(p.Z+normal.Z*nudge));
                templateWriter.Write(Checked(uv[i].X/16));
            }
            Vertex(a,0);Vertex(b,1);Vertex(c,2);Vertex(d,3);
            foreach (var point in uv) templateWriter.Write(Checked(point.Y/16));
            templateWriter.Write(normal.X);templateWriter.Write(normal.Y);templateWriter.Write(normal.Z);
            templateWriter.Write((float)((tile?.Index ?? 0) | (glow ? 2048:0)));
            uint opacity=block.Water ? 180u:translucent && tile==null ? 105u:255u;
            uint color=(opacity<<24)|(tile==null ? rgb:0xffffffu);
            var neighbor=side is >=0 and <6 ? Directions[side]:default;
            int Corner(ModelPoint p) => ((neighbor.X!=0 ? p.Z:p.X)>0.5 ? 1:0) |
                ((neighbor.Y!=0 ? p.Z:p.Y)>0.5 ? 2:0);
            int corners=Corner(a)|(Corner(b)<<2)|(Corner(c)<<4)|(Corner(d)<<6);
            faces.Add(new(template,neighbor,color,tile!=null && tint,glass,corners));
        }

        void Box(double x0,double y0,double z0,double x1,double y1,double z1,string top,string bottom,string side) {
            ModelUv[] uv=[new(0,0),new(16,0),new(16,16),new(0,16)];
            bool tint=leaves || block.Water;
            Add(new(x0,y1,z1),new(x0,y1,z0),new(x0,y0,z0),new(x0,y0,z1),uv,side,x0==0 ? 0:-1,tint);
            Add(new(x1,y1,z0),new(x1,y1,z1),new(x1,y0,z1),new(x1,y0,z0),uv,side,x1==1 ? 1:-1,tint);
            Add(new(x0,y0,z0),new(x1,y0,z0),new(x1,y0,z1),new(x0,y0,z1),uv,bottom,y0==0 ? 2:-1,tint);
            Add(new(x0,y1,z0),new(x0,y1,z1),new(x1,y1,z1),new(x1,y1,z0),uv,top,y1==1 || fluid ? 3:-1,tint || id=="grass_block");
            Add(new(x0,y1,z0),new(x1,y1,z0),new(x1,y0,z0),new(x0,y0,z0),uv,side,z0==0 ? 4:-1,tint);
            Add(new(x1,y1,z1),new(x0,y1,z1),new(x0,y0,z1),new(x1,y0,z1),uv,side,z1==1 ? 5:-1,tint);
        }
    }

    private bool Covered(GridCell p,WorldBlock? current=null) {
        var adjacent=at(p.X,p.Y,p.Z);
        if (adjacent.Air) return false;
        if (current is { } state && adjacent==state && (state.Water || state.Name.Contains("glass",StringComparison.Ordinal))) return true;
        return Resolve(adjacent).Solid;
    }

    private ushort Ambient(GridCell p,GridCell direction,int corners) {
        if (!lighting || direction==default) return ushort.MaxValue;
        var a=direction.X!=0 ? Directions[5]:Directions[1];
        var b=direction.Y!=0 ? Directions[5]:Directions[3];
        var front=p+direction;
        int value=0;
        for (int i=0;i<4;i++) {
            int corner=corners>>(i*2);
            var x=(corner&1)!=0 ? a:new GridCell(-a.X,-a.Y,-a.Z);
            var y=(corner&2)!=0 ? b:new GridCell(-b.X,-b.Y,-b.Z);
            int sides=(Covered(front+x) ? 1:0)+(Covered(front+y) ? 1:0);
            int occupied=sides==2 ? 3:sides+(Covered(front+x+y) ? 1:0);
            value |= (15-occupied*2)<<(4*i);
        }
        return (ushort)value;
    }

    internal void Add(int x,int y,int z,WorldBlock block,string biome) {
        if (block.Air) return;
        if ((blocks++&1023)==0) token.ThrowIfCancellationRequested();
        var material=Resolve(block);
        var location=new GridCell(x,y,z);
        foreach (var face in material.Faces) {
            if (face.Neighbor!=default && Covered(location+face.Neighbor,block)) continue;
            if (++visible>1600000) throw new IOException("显示面超过 160 万个，请选择更小范围或降低切片。");
            var writer=face.Translucent ? alphaWriter:solidWriter;
            writer.Write(checked((ushort)(x-origin.X)));
            writer.Write(checked((ushort)(y-origin.Y)));
            writer.Write(checked((ushort)(z-origin.Z)));
            writer.Write(face.Index);
            writer.Write(face.Tint ? (face.Color&0xff000000u)|Tint(block,biome):face.Color);
            writer.Write((ushort)material.Index);
            writer.Write(Ambient(location,face.Neighbor,face.Corners));
        }
    }

    internal ScenePacket Finish() {
        token.ThrowIfCancellationRequested();
        if (visible==0) throw new IOException("当前范围和高度没有可见方块。");
        int opaque=checked((int)(solid.Length/16)),transparent=checked((int)(alpha.Length/16));
        using var packed=new MemoryStream();
        using (var deflate=new DeflateStream(packed,CompressionLevel.Fastest,true)) {
            solid.Position=0;alpha.Position=0;
            solid.CopyTo(deflate);alpha.CopyTo(deflate);
        }
        if (packed.Length+geometry.Length+atlas.Length>12L<<20 ||
            palette.Sum(p=>p.name.Length+p.label.Length+(p.properties?.Length ?? 0))>750000)
            throw new IOException("场景超过单次预览上限，请选择更小范围。");
        return new(origin.X,origin.Y,origin.Z,extent.X,extent.Y,extent.Z,blocks,opaque,transparent,
            (int)(geometry.Length/96),(int)(atlas.Length/1024),packed.ToArray(),geometry.ToArray(),atlas.ToArray(),
            palette.ToArray(),assets.Limited || limited,assets.Archives);
    }

    public void Dispose() {
        solidWriter.Dispose();alphaWriter.Dispose();templateWriter.Dispose();atlas.Dispose();
    }
}
