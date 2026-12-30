// SPDX-License-Identifier: MPL-2.0
using PCLLF.WorldPreview.Core.VoxelEngine;

namespace PCLLF.WorldPreview.Core;

public sealed record SavedBiomeSample(string Name,int X,int Y,int Z,int Count);
public sealed record SavedStructureStart(string Name,int X,int Z);
public sealed record SavedAreaSurvey(int Loaded,int Skipped,int Regions,bool Limited,
    IReadOnlyList<SavedBiomeSample> Biomes,IReadOnlyList<SavedStructureStart> Structures);

public sealed partial class SaveWorldSource
{
    /// <summary>Read a bounded area of actual Anvil columns without filling gaps from the seed.</summary>
    public Task<SavedAreaSurvey> SurveyAsync(WorldDimension dimension,int x,int y,int z,int radius,CancellationToken token) =>
        Task.Run(()=>Survey(dimension,x,y,z,radius,token),token);

    private SavedAreaSurvey Survey(WorldDimension dim,int x,int y,int z,int radius,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(dim)) throw new ArgumentOutOfRangeException(nameof(dim));
        new SavedPoint(dim, x, y, z).Validate(Height(dim));
        if (radius is <1 or >30)
            throw new ArgumentOutOfRangeException(nameof(radius));
        long Distance(int a,int b) => ((long)a-x)*(a-x)+((long)b-z)*(b-z);
        var center=new ChunkKey(dim,x>>4,z>>4);
        var regions=new Dictionary<(int X,int Z),AnvilRegionReader?>();
        var biomes=new Dictionary<string,SavedBiomeSample>(StringComparer.Ordinal);
        var starts=new List<SavedStructureStart>();
        bool limited=false;
        long available=192L<<20;
        int loaded=0,skipped=0;
        try
        {
            foreach (var key in VoxelChunkWindow.Spiral(center,radius))
            {
                token.ThrowIfCancellationRequested();
                if (disposed) throw new ObjectDisposedException(nameof(SaveWorldSource));
                if (available<=0 || starts.Count>=2048 || biomes.Count>=2048) {limited=true;break;}
                (int X,int Z) region=(key.ChunkX>>5,key.ChunkZ>>5);
                try
                {
                    if (!regions.TryGetValue(region,out var reader))
                        regions[region]=reader=OpenRegion(dim,region.X,region.Z);
                    if (reader==null || reader.Stamp(key)==0) continue;
                    var features=new List<string>();
                    var column=reader.Read(key,token,y,features);
                    if (column==null) continue;
                    available-=column.Bytes;
                    loaded++;
                    int left=key.ChunkX*16,top=key.ChunkZ*16;
                    foreach (string id in features.Distinct(StringComparer.Ordinal))
                        starts.Add(new(id,left+8,top+8));
                    // The Anvil biome lattice uses one cell for each 4³ block group.
                    for (int i=2;i<16;i+=4) for (int j=2;j<16;j+=4)
                    {
                        int bx=left+i,bz=top+j;
                        int by=y==Height(dim).Surface ? column.Top(bx,bz,y).Y:y;
                        if (by==int.MinValue) continue;
                        string id=column.BiomeAt(bx,by,bz);
                        if (id.Length is 0 or >150 || id.Any(char.IsControl)) continue;
                        biomes.TryGetValue(id,out var previous);
                        biomes[id]=previous==null || Distance(bx,bz)<Distance(previous.X,previous.Z)
                            ? new(id,bx,by,bz,(previous?.Count ?? 0)+1)
                            : previous with {Count=previous.Count+1};
                    }
                }
                catch (Exception e) when (Invalid(e))
                {
                    regions.TryAdd(region,null);
                    skipped++;
                }
            }
            return new(loaded,skipped,regions.Values.Count(r=>r!=null),limited,
                biomes.Values.OrderBy(b=>Distance(b.X,b.Z)).ToArray(),
                starts.OrderBy(p=>Distance(p.X,p.Z)).ToArray());
        }
        finally {foreach (var reader in regions.Values) reader?.Dispose();}
    }
}
