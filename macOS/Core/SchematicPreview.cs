// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using SchematicKit;

namespace PCLLF.Mac;

internal static partial class Host {
    // Metadata and a light fallback use a bounded overview. The Metal viewer
    // requests the original, oriented block states through the scene action.
    static object SchematicPreview(JObject input, CancellationToken token) {
        var (kind,folder) = ResourceFolder(input);
        if (kind != 4) throw new IOException("请选择投影文件。");
        string file = ValidateLocalSelection(input,folder,kind);
        if (Directory.Exists(file)) throw new IOException("请选择文件夹内的投影。");
        var (data,meta) = SchematicService.Read(file,token);
        ValidateLocalSelection(input,folder,kind);
        if (data.Error != null && meta.Format != SchematicFormat.Mcedit)
            throw new InvalidDataException(data.Error);
        if (input.Value<string>("action")=="scene") {
            var scene = SchematicScene(input,data,token);
            ValidateLocalSelection(input,folder,kind);
            return scene;
        }
        var counts = new Dictionary<string,int>(StringComparer.Ordinal);
        foreach (var block in data.Blocks) {
            token.ThrowIfCancellationRequested();
            if (block.Name.Length > 256 || (counts.Count >= 4096 && !counts.ContainsKey(block.Name)))
                throw new InvalidDataException("投影的方块种类或名称长度超过预览上限。");
            counts[block.Name] = counts.GetValueOrDefault(block.Name) + 1;
        }
        var palette = counts.OrderByDescending(pair=>pair.Value).ThenBy(pair=>pair.Key,StringComparer.Ordinal)
            .Select(pair=>new {name=pair.Key,count=pair.Value}).ToArray();
        var indices = palette.Select((item,index)=>(item.name,index)).ToDictionary(x=>x.name,x=>x.index);
        var cells = new Dictionary<(int X,int Y,int Z),int>();
        int scale = 1;
        if (data.TryGetBounds(out int x0,out int y0,out int z0,out _,out _,out _)) {
            const int limit = 12000;
            for (;;scale *= 2) {
                cells.Clear();
                foreach (var b in data.Blocks) {
                    token.ThrowIfCancellationRequested();
                    var pos = ((b.X-x0)/scale,(b.Y-y0)/scale,(b.Z-z0)/scale);
                    cells[pos] = indices[b.Name];
                    if (cells.Count > limit) break;
                }
                if (cells.Count <= limit) break;
            }
        }
        var voxels = new int[cells.Count*4];
        int i = 0;
        foreach (var ((x,y,z),color) in cells) {
            voxels[i++] = x; voxels[i++] = y; voxels[i++] = z; voxels[i++] = color;
        }
        return new {
            info=meta.BuildDetailText(file,new FileInfo(file).Length),
            dimensions=data.IsEmpty ? meta.EnclosingSize : $"{data.Width} × {data.Height} × {data.Length}",
            warning=data.Error ?? (data.IsEmpty ? "未找到可预览的非空气方块。" : null),
            count=data.Blocks.Count, scale, palette, voxels,
            bottom=data.IsEmpty ? (int?)null:data.Blocks.Min(b=>b.Y),
            top=data.IsEmpty ? (int?)null:data.Blocks.Max(b=>b.Y)
        };
    }
}
