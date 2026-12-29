// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLLF.Mac.Rendering;
using PCLLF.WorldPreview.Core;
using SchematicKit;

namespace PCLLF.Mac;

internal static partial class Host {
    private static ClientAssets VisualAssets(JObject input,CancellationToken token) {
        if (input["root"]==null || input["id"]==null || input.Value<bool?>("textures")==false) return new(null,null,Boundary,token);
        string game=InstanceDirectory(input),root=Root(input),id=Name(input.Value<string>("id") ?? "");
        string jar=id;
        try {jar=ReadProfile(root,id).Jar;}
        catch (Exception e) when (e is IOException or InvalidDataException or Newtonsoft.Json.JsonException) {}
        var file=Under(root,"versions",Name(jar),jar+".jar");
        return new(File.Exists(file) ? file:null,game,Boundary,token);
    }

    private static object SchematicScene(JObject input,SchematicData data,CancellationToken token) {
        if (!data.TryGetBounds(out int left,out int bottom,out int front,out int right,out int top,out int back))
            throw new IOException("投影里没有可显示的方块。");
        int first=input.Value<int?>("firstLayer") ?? bottom,last=input.Value<int?>("lastLayer") ?? top;
        if (first<bottom || last>top || first>last) throw new IOException("请选择投影范围内的有效高度。");
        var cells=new Dictionary<GridCell,WorldBlock>();
        foreach (var b in data.Blocks) {
            token.ThrowIfCancellationRequested();
            if (b.Y<first || b.Y>last) continue;
            if (cells.Count>=2500000) throw new IOException("所选范围内的方块过多，请缩小切片范围。");
            cells[new(b.X,b.Y,b.Z)]=new(b.Name,b.Properties);
        }
        if (cells.Count==0) throw new IOException("所选切片中没有方块。");
        var size=new GridCell(checked(right-left+1),checked(last-first+1),checked(back-front+1));
        using var assets=VisualAssets(input,token);
        using var mesh=new VoxelMesh(assets,new(left,first,front),size,(x,y,z)=>cells.GetValueOrDefault(new(x,y,z)),
            input.Value<bool?>("lighting")!=false,token);
        foreach (var (p,block) in cells) mesh.Add(p.X,p.Y,p.Z,block,"plains");
        return new {mesh=mesh.Finish(),bottom,top,actual=0,projected=0,skipped=0};
    }

    private static async Task<object> WorldScene(PreviewWorld world,JObject input,WorldDimension dim,int x,int y,int z,
        CancellationToken token) {
        int radius=input.Value<int?>("radius") ?? 3,depth=input.Value<int?>("depth") ?? 40;
        if (radius is <1 or >5 || depth is <4 or >128) throw new IOException("三维预览范围或深度无效。");
        bool fallback=world.ForecastVisible && world.HasHeightPrediction(dim);
        int left=((x>>4)-radius)*16,front=((z>>4)-radius)*16;
        int chunks=radius*2+1,side=chunks*16;
        var columns=new ChunkColumnData?[chunks*chunks];
        bool exact=world.Actual==null && input.Value<bool>("exact");
        var vanilla=exact ? await GenerateVanilla(world,input,dim,left>>4,front>>4,chunks,columns,token):new VanillaResult();
        if (world.Actual==null && !fallback && vanilla.Generated==0)
            throw new IOException((vanilla.Notice ?? "")+"此维度不能预测高度。可启用原版生成，或在二维地图查看群系。");
        if (exact) Report("正在构建方块模型…",0.90);
        int actual=0,projected=0,skipped=0;
        await Parallel.ForEachAsync(Enumerable.Range(0,columns.Length),
            new ParallelOptions {MaxDegreeOfParallelism=4,CancellationToken=token},async(index,ct)=>{
                if (columns[index]!=null) return;
                var key=new ChunkKey(dim,(left>>4)+index%chunks,(front>>4)+index/chunks);
                if (world.Actual!=null) {
                    var result=world.Actual.ReadChunk(key,ct);
                    if (result.Status==ChunkStatus.TransientCorrupt) {Interlocked.Increment(ref skipped);return;}
                    if (result.Data!=null) {
                        columns[index]=result.Data;
                        Interlocked.Increment(ref actual);
                        return;
                    }
                }
                if (fallback) {
                    columns[index]=await world.Forecast!.LoadChunkAsync(key,ct);
                    if (columns[index]!=null) Interlocked.Increment(ref projected);
                }
            });
        token.ThrowIfCancellationRequested();
        world.Verify();
        if (actual+projected+vanilla.Generated==0) throw new IOException("附近没有已保存的区块。请选择已有地形或启用种子预测。");
        int highest=int.MinValue;
        var heights=new int[side*side];
        for (int j=0;j<side;j++) for (int i=0;i<side;i++) {
            if (i==0) token.ThrowIfCancellationRequested();
            var column=columns[(j>>4)*chunks+(i>>4)];
            int h=column?.Top(left+i,front+j,y).Y ?? int.MinValue;
            heights[j*side+i]=h;
            if (h!=int.MinValue) highest=Math.Max(highest,h);
        }
        if (highest==int.MinValue) throw new IOException("此切片附近没有地形，请调整高度或地图中心。");
        int bottom=Math.Max(world.Bounds(dim).Min,highest-depth+1);
        WorldBlock At(int bx,int by,int bz) {
            int i=bx-left,j=bz-front;
            if ((uint)i>=side || (uint)j>=side || by<bottom || by>heights[j*side+i]) return default;
            return columns[(j>>4)*chunks+(i>>4)]?.BlockAt(bx,by,bz) ?? default;
        }
        using var assets=exact ? new ClientAssets(input.Value<bool?>("textures")==false ? null:vanilla.Client,
            null,Boundary,token):VisualAssets(input,token);
        using var mesh=new VoxelMesh(assets,new(left,bottom,front),new(side,highest-bottom+1,side),At,
            input.Value<bool?>("lighting")!=false,token);
        for (int j=0;j<side;j++) for (int i=0;i<side;i++) {
            if (i==0) token.ThrowIfCancellationRequested();
            var column=columns[(j>>4)*chunks+(i>>4)];
            if (column==null) continue;
            int ceiling=heights[j*side+i],bx=left+i,bz=front+j;
            for (int by=ceiling;by>=bottom;by--) {
                var block=column.BlockAt(bx,by,bz);
                if (!block.Air) mesh.Add(bx,by,bz,block,column.BiomeAt(bx,by,bz));
            }
        }
        object? sample=null;
        if (vanilla.Generated>0) {
            // Vanilla stores biomes on an aligned 4×4×4 grid. Retain the actual
            // cells to inspect a picked voxel without querying the predictor.
            int baseline=bottom>>2,n=side>>2,levels=(highest>>2)-baseline+1;
            var cells=new ushort[n*n*levels];
            var palette=new Dictionary<string,ushort>(StringComparer.Ordinal);
            for (int layer=0;layer<levels;layer++) for (int j=0;j<n;j++) for (int i=0;i<n;i++) {
                var data=columns[(j>>2)*chunks+(i>>2)];
                if (data?.Fidelity!=ChunkFidelity.FullBlocks) continue;
                string biome=data.BiomeAt(left+i*4,(baseline+layer)*4,front+j*4);
                if (!palette.TryGetValue(biome,out var index)) palette.Add(biome,index=checked((ushort)(palette.Count+1)));
                cells[layer*n*n+j*n+i]=index;
            }
            sample=new {baseline,n,biomes=palette.Keys.ToArray(),
                cells=System.Runtime.InteropServices.MemoryMarshal.AsBytes(cells.AsSpan()).ToArray()};
        }
        return new {mesh=mesh.Finish(),bottom,top=highest,actual,projected,skipped,
            generated=vanilla.Generated,cacheHits=vanilla.Hits,notice=vanilla.Notice,sample};
    }
}
