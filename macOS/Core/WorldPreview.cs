// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.WorldPreview.Core;
using PCLLF.WorldPreview.Core.Worker;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed record MapPoint(int x,int z,string name,int kind=0,int? y=null,int dimension=0);
    private sealed class PreviewWorld:IDisposable {
        internal readonly SeedWorldSource? Forecast;
        internal readonly SaveWorldSource? Actual;
        internal readonly IWorldTileSource Tiles;
        internal readonly string Storage,Key,Title,Version;
        internal readonly bool Legacy;
        internal readonly MapPoint? Player,Spawn;
        private readonly DirectoryBinding storage;
        private readonly DirectoryBinding? save;

        internal PreviewWorld(JObject input,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            Storage=Root(new JObject {["root"]=input.Value<string>("storage")});
            storage=DirectoryBinding.Capture(Storage);
            if (input.Value<string>("world") is string world) {
                string folder = QuickPlayWorldRules.WorldPath(InstanceDirectory(input),Name(world),Boundary);
                save=DirectoryBinding.Capture(folder);
                _ = Under(folder,"level.dat");
                var metadata = WorldMetadataFiles.Read(folder,true,Boundary) ?? throw new IOException("无法读取存档信息。");
                save.Verify();
                Title=metadata.Name ?? world;
                Version=metadata.VersionName ?? "";
                string? release = System.Version.TryParse(Version,out _) ? SeedWorldSource.ResolveVersion(Version):null;
                Legacy=metadata.DataVersion is int number ? number < 2825 :
                    release!=null && System.Version.Parse(release)<new Version(1,18);
                if (metadata.Seed is long seed && release!=null) Forecast=new(seed,release);
                Player=Spot(metadata.PlayerX,metadata.PlayerZ,"玩家位置",metadata.PlayerDimension);
                Spawn=Spot(metadata.SpawnX,metadata.SpawnZ,"出生点",metadata.SpawnDimension,metadata.SpawnY);
                Key=WorldPinStore.SourceKey($"save/{save.Device}/{save.Inode}/{folder}/{metadata.Seed}");
                string cache=Under(Storage,"WorldExplorer","Cache",Key);
                foreach (var dimension in new[] {"0","1","-1"}) _=Under(cache,dimension);
                Actual=new SaveWorldSource(folder,Pin(Player),Pin(Spawn),
                    (WorldDimension)(Player?.dimension ?? 0),Legacy,cache,(WorldDimension)(Spawn?.dimension ?? 0));
                bool overlay=Forecast!=null && input.Value<bool>("overlay");
                double alpha=input.Value<double?>("opacity") ?? 0.65;
                if (!double.IsFinite(alpha)) throw new IOException("无效的图层透明度。");
                Tiles=Forecast==null ? Actual:new CompositeWorldTileSource(Actual,Forecast) {Overlay=overlay,Opacity=Math.Clamp(alpha,0.1,1)};
            } else {
                string source=input.Value<string>("seed")?.Trim() ?? "";
                Version=input.Value<string>("version") ?? "";
                if (source.Length is 0 or >256 || source.Any(char.IsControl) ||
                    !SeedWorldSource.Versions.Contains(Version) && !WorldGenRuntime.Versions.Contains(Version))
                    throw new IOException("请输入有效种子并选择支持的 Java 版版本。");
                long seed=SeedWorldSource.ParseSeed(source);
                string generation=SeedWorldSource.Versions.Contains(Version) ? Version:SeedWorldSource.ResolveVersion(Version);
                Forecast=new(seed,generation);
                Tiles=Forecast; Legacy=Forecast.LegacyHeight;
                Title="Java "+Version;
                Key=WorldPinStore.SourceKey(generation==Version ? Forecast.SourceId:Forecast.SourceId+"/"+Version);
                if (input.Value<string>("action")=="open") {
                    var spawn=Forecast.Spawn();
                    Spawn=new(spawn.X,spawn.Z,spawn.Label);
                }
            }
            if (input.Value<string>("expected") is string expected && expected!=Key) {
                Dispose();
                throw new IOException("存档或种子已变化，请重新打开地图。");
            }
        }
        private static WorldFeaturePin? Pin(MapPoint? point) => point==null ? null:new(point.x,point.z,point.name);
        private static MapPoint? Spot(int? x,int? z,string name,string? dimension,int? height=null) {
            if (x is not (>=-30000000 and <=30000000) || z is not (>=-30000000 and <=30000000)) return null;
            int? dim=dimension switch {
                null or "" or "0" or "minecraft:overworld" or "overworld"=>0,
                "-1" or "minecraft:the_nether" or "the_nether"=>-1,
                "1" or "minecraft:the_end" or "the_end"=>1,
                _=>null
            };
            return dim.HasValue ? new(x.Value,z.Value,name,0,height,dim.Value):null;
        }
        internal WorldHeight Bounds(WorldDimension dim) => Actual?.Height(dim) ?? WorldHeight.For(dim,Legacy);
        internal void Verify() {storage.Verify(); save?.Verify(); boundDirectory?.Verify();}
        internal bool ForecastVisible => Actual==null || Tiles is CompositeWorldTileSource {Overlay:true};
        internal bool HasHeightPrediction(WorldDimension dimension) =>
            Forecast!=null && dimension!=WorldDimension.Nether &&
            (dimension!=WorldDimension.End || System.Version.Parse(Forecast.TargetVersion)>=new Version(1,9));
        internal WorldPinStore Marks() => new(Under(Storage,"WorldExplorer","pins.json"));
        public void Dispose() => Tiles.Dispose();
    }

    private static WorldDimension PreviewDimension(JObject input) => input.Value<int>("dimension") switch {
        0=>WorldDimension.Overworld,1=>WorldDimension.End,-1=>WorldDimension.Nether,
        _=>throw new IOException("请选择主世界、下界或末地。")
    };
    private static int Coordinate(JObject input,string name) {
        if (input[name] is not JValue {Type:JTokenType.Integer} || input.Value<long>(name) is <-30000000 or >30000000)
            throw new IOException("地图坐标需要在 ±30000000 范围内。");
        return input.Value<int>(name);
    }
    private static int PreviewY(JObject input,WorldHeight bounds) {
        int y=input.Value<int?>("y") ?? bounds.Surface;
        if (y<bounds.Min || y>bounds.Max) throw new IOException($"此维度的 Y 坐标应在 {bounds.Min} 至 {bounds.Max} 之间。");
        return y;
    }

    private static MapPoint[] SavedPins(PreviewWorld world) => world.Marks().Load(world.Key)
        .Select(p=>new MapPoint(p.X,p.Z,p.Note,-1,p.Y,(int)p.Dimension)).ToArray();

    private static object EditWorldPin(PreviewWorld world,JObject input) {
        world.Verify();
        var dimension=PreviewDimension(input);
        int x=Coordinate(input,"x"),z=Coordinate(input,"z"),y=PreviewY(input,world.Bounds(dimension));
        bool remove=input.Value<string>("action")=="removePin";
        string note=input.Value<string>("note")?.Trim() ?? "";
        if (input.Value<bool?>("confirmed")!=true || input.Value<string>("expected")!=world.Key ||
            (!remove && (note.Length is 0 or >128 || note.Any(char.IsControl))))
            throw new IOException("请先确认标记，名称限 1 至 128 个字符。");
        string folder=Under(world.Storage,"WorldExplorer");
        Directory.CreateDirectory(folder);
        using var lease=new FileStream(Under(folder,".pins.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        world.Marks().Save(new WorldPin(world.Key,dimension,x,y,z,note),remove);
        return new {pins=SavedPins(world)};
    }

    static async Task<object> WorldPreview(JObject input,CancellationToken token) {
        string? action=input.Value<string>("action");
        if (action=="catalog") {
            return new {
                versions=SeedWorldSource.Versions.Concat(WorldGenRuntime.Versions).Distinct()
                    .OrderByDescending(System.Version.Parse).ToArray(),
                structures=Enumerable.Range(1,SeedWorldSource.Structures.Length-1).Select(type=>new {
                    type,name=SeedWorldSource.Structures[type],
                    dimension=(int)Enum.GetValues<WorldDimension>().Single(d=>SeedWorldSource.InDimension(type,d))
                })
            };
        }
        using var world=new PreviewWorld(input,token);
        if (action is "inspectVanilla" or "installVanillaSupport")
            return await InspectVanilla(world,input,action=="installVanillaSupport",token);
        if (action=="open") {
            var biomes=world.Forecast?.BiomeNames(token).Select(name=>new {name,key=BiomeKey.Of(name)}).ToArray() ?? [];
            MapPoint[] marks;
            string? pinWarning=null;
            try {marks=SavedPins(world);}
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException or InvalidDataException) {
                marks=[];pinWarning="无法读取本地标记，原文件已保留。";
            }
            return new {
                key=world.Key,title=world.Title,version=world.Version,seed=world.Forecast?.Seed.ToString(CultureInfo.InvariantCulture),
                generation=world.Forecast?.TargetVersion,experimental=world.Forecast?.Experimental ?? false,
                exactJava=world.Actual==null ? WorldGenRuntime.Requirements(world.Version)?.Java:null,
                legacy=world.Legacy,saved=world.Actual!=null,player=world.Player,spawn=world.Spawn,
                biomes,pins=marks,pinWarning
            };
        }
        if (action is "savePin" or "removePin") return EditWorldPin(world,input);
        var dim=PreviewDimension(input);
        int x=Coordinate(input,"x"),z=Coordinate(input,"z"),y=PreviewY(input,world.Bounds(dim));
        object result = action switch {
            "map"=>await RenderMap(world,input,dim,x,y,z,token),
            "scene"=>await WorldScene(world,input,dim,x,y,z,token),
            "probe"=>ProbeMap(world,dim,x,y,z),
            _=>throw new IOException("不支持此地图操作。")
        };
        world.Verify();
        return result;
    }

    private static object ProbeMap(PreviewWorld world,WorldDimension dimension,int x,int y,int z) {
        WorldPointProbe? exact=world.Actual?.ProbePoint(dimension,x,z,y);
        var info=exact ?? (world.ForecastVisible ? world.Forecast?.ProbePoint(dimension,x,z,y):null);
        return new {x,z,height=exact==null && !world.HasHeightPrediction(dimension) ? null:info?.Height,
            block=info?.Block ?? "",biome=info?.Biome ?? "",saved=exact!=null,known=info!=null,
            slime=dimension==WorldDimension.Overworld && world.Forecast!=null ?
                (bool?)world.Forecast.IsSlimeChunk(x>>4,z>>4):null};
    }

    static async Task<object> WorldSearch(JObject input,CancellationToken token) {
        using var world=new PreviewWorld(input,token);
        var dimension=PreviewDimension(input);
        int x=Coordinate(input,"x"),z=Coordinate(input,"z"),y=PreviewY(input,world.Bounds(dimension));
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        if (input.Value<string>("action")=="survey") {
            var source=world.Actual ?? throw new IOException("请先选择本地存档。");
            int radius=input.Value<int?>("radius") ?? 16;
            if (radius is <1 or >30) throw new IOException("请选择 1 到 30 个区块的搜索半径。");
            var report=await source.SurveyAsync(dimension,x,y,z,radius,limit.Token);
            world.Verify();
            return new {
                x,y,z,dimension=(int)dimension,radius,
                loaded=report.Loaded,skipped=report.Skipped,regions=report.Regions,limited=report.Limited,
                biomes=report.Biomes.Select(b=>new {name=b.Name,key=BiomeKey.Of(b.Name),x=b.X,y=b.Y,z=b.Z,count=b.Count}),
                structures=report.Structures.Select(s=>new {name=s.Name,x=s.X,z=s.Z})
            };
        }
        var forecast=world.Forecast ?? throw new IOException("存档没有可用的种子或生成版本。");
        WorldFeaturePin? result;
        if (input.Value<string>("biome") is {Length:>0} biome) {
            if (!forecast.BiomeNames(token).Contains(biome)) throw new IOException("请选择这个版本支持的群系。");
            result=await forecast.FindBiomeAsync(dimension,x,z,y,biome,limit.Token);
        } else {
            int type=input.Value<int>("type");
            if (!SeedWorldSource.InDimension(type,dimension)) throw new IOException("此结构不属于当前维度。");
            result=await forecast.FindStructureAsync(dimension,x,z,type,limit.Token);
        }
        world.Verify();
        return new {point=result is { } pin ? new MapPoint(pin.X,pin.Z,pin.Label,pin.Type,null,(int)dimension):null};
    }

    private static async Task<object> RenderMap(PreviewWorld world,JObject input,WorldDimension dim,int x,int y,int z,CancellationToken token) {
        int zoom=input.Value<int>("zoom"),width=input.Value<int?>("width") ?? 640,height=input.Value<int?>("height") ?? 384;
        if (zoom is <0 or >6 || width is <64 or >1024 || height is <64 or >768)
            throw new IOException("地图预览尺寸或比例超出范围。");
        int step=1<<zoom,n=world.Tiles.TilePixelSize;
        int left=(x>>zoom)-width/2,top=(z>>zoom)-height/2;
        var types=(input["structures"] as JArray)?.Values<int>().Distinct().Where(t=>SeedWorldSource.InDimension(t,dim)).ToArray() ?? [];
        bool forecastHeight = world.HasHeightPrediction(dim);
        bool shade=input.Value<bool?>("shading")!=false && (!world.ForecastVisible || forecastHeight);
        bool slime=input.Value<bool>("slime") && world.Forecast!=null && dim==WorldDimension.Overworld;
        int? focus=input.Value<int?>("focusBiome");
        var options=new TileRenderOptions(shade,slime);
        var pixels=new int[width*height];
        var biomes=new int[width*height];
        var levels=new short[width*height];
        Array.Fill(levels,short.MinValue);
        var actual=new byte[width*height];
        int loaded=0,skipped=0,hits=0;
        static int Floor(int value,int size)=>value/size - (value%size<0 ? 1:0);
        List<TileKey> keys=[];
        for (int tz=Floor(top,n);tz<=Floor(top+height-1,n);tz++)
            for (int tx=Floor(left,n);tx<=Floor(left+width-1,n);tx++) keys.Add(new(dim,zoom,tx,tz,y));
        await Parallel.ForEachAsync(keys,new ParallelOptions {CancellationToken=token,MaxDegreeOfParallelism=world.Actual==null ? 4:2},
            async (key,ct)=>{
                var tile=await world.Tiles.RenderTileAsync(key,options,ct);
                if (tile==null) return;
                Interlocked.Add(ref loaded,tile.LoadedChunks);
                Interlocked.Add(ref skipped,tile.SkippedChunks);
                Interlocked.Add(ref hits,tile.CacheHits);
                int startX=key.TileX*n-left,startZ=key.TileZ*n-top;
                for (int j=Math.Max(0,-startZ);j<Math.Min(n,height-startZ);j++) {
                    for (int i=Math.Max(0,-startX);i<Math.Min(n,width-startX);i++) {
                        int at=(j+startZ)*width+startX+i,source=j*n+i;
                        int color=tile.Bgra[source];
                        int biome=tile.Biomes?[source] ?? 0;
                        if (focus.HasValue && biome!=focus.Value) {
                            int dimmer=(color & 0x00fcfcfc)>>2;
                            color=(color & unchecked((int)0xff000000))|dimmer;
                        }
                        pixels[at]=color;
                        biomes[at]=biome;
                        actual[at]=tile.Explored?[source] ?? 0;
                        if (actual[at]!=0 || forecastHeight)
                            levels[at]=tile.Heights?[source] ?? short.MinValue;
                    }
                }
            });
        if (input.Value<bool>("borders")) {
            for (int j=1;j<height;j++) for (int i=1;i<width;i++) {
                int p=j*width+i;
                if (biomes[p]!=0 && (biomes[p]!=biomes[p-1] || biomes[p]!=biomes[p-width]))
                    pixels[p]=(pixels[p]&unchecked((int)0xff000000))|((pixels[p]&0x00fefefe)>>1);
            }
        }
        var landmarks=await world.Tiles.QueryFeaturesAsync(dim,left*step,top*step,(left+width)*step,(top+height)*step,new(types,200),token);
        var markers=landmarks.Select(p=>new MapPoint(p.X,p.Z,p.Label,p.Type,null,(int)dim)).ToList();
        return new {
            width,height,left=left*step,top=top*step,step,loaded,skipped,hits,markers,
            pixels=MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray(),biomes=MemoryMarshal.AsBytes(biomes.AsSpan()).ToArray(),
            heights=MemoryMarshal.AsBytes(levels.AsSpan()).ToArray(),actual
        };
    }
}
