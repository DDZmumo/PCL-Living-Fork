// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    // PageInstanceOverall.Components.RefreshStats: enumerate one level only.
    // Do not scan mod metadata or decode the world's level.dat just to count.
    static object InstanceStats(JObject input, CancellationToken token) {
        string instance = InstanceDirectory(input);
        var binding = DirectoryBinding.Capture(instance);
        int? Count(string subdirectory, bool folders, params string[] endings) {
            try {
                var dir = new DirectoryInfo(Under(instance,subdirectory));
                if (!dir.Exists) return 0;
                int count = 0;
                foreach (var entry in dir.EnumerateFileSystemInfos()) {
                    token.ThrowIfCancellationRequested();
                    if (entry.Name.StartsWith('.') || entry.LinkTarget != null) continue;
                    if (entry is DirectoryInfo ? folders : endings.Any(s => entry.Name.EndsWith(s,StringComparison.OrdinalIgnoreCase)))
                        count++;
                }
                return count;
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                return null;
            }
        }
        var result = new {
            mods = Count("mods",false,".jar",".jar.disabled",".zip"),
            packs = Count("resourcepacks",true,".zip"),
            shaders = Count("shaderpacks",true,".zip"),
            saves = Count("saves",true),
            screenshots = Count("screenshots",false,".png",".jpg",".jpeg",".bmp")
        };
        binding.Verify();
        return result;
    }
}
