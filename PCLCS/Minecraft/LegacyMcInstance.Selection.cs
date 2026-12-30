// SPDX-License-Identifier: MPL-2.0
using PCLCS.Applications;

namespace PCLCS;

public partial class LegacyMcInstance<TSelf, TState, TCard>
    where TSelf : LegacyMcInstance<TSelf, TState, TCard>
    where TState : struct, Enum where TCard : struct, Enum {
    public LauncherInstance CaptureSelection() => new(PathVersion) {
        Presentation = new(Config.ContextStamp, Config.PreferenceCacheNamespace, Info, logo,
            StateCode, CardCode, IsStar, UsesMmcBackend, CopyVersion(version))
    };

    public TSelf RestoreSelection(LauncherInstance item) {
        if (!LauncherSelection.SamePath(PathVersion, item.Path)) throw new ArgumentException("实例路径不一致。", nameof(item));
        if (item.Presentation is not { } data) return Self;
        if (Config.ContextStamp != data.Identity || Config.PreferenceCacheNamespace != data.CacheNamespace)
            throw new IOException("实例身份已经变化，请刷新实例列表。");
        Info = data.Info;
        logo = data.Logo;
        StateCode = data.State;
        CardCode = data.DisplayType;
        IsStar = data.Starred;
        UsesMmcBackend = data.Managed;
        version = CopyVersion(data.Version);
        // Durable instance data (including managed projections) is still loaded locally on demand.
        return Self;
    }

    private static McVersion? CopyVersion(McVersion? source) {
        if (source == null) return null;
        var copy = new McVersion(source.VanillaName, source.Reliable) {
            Vanilla = source.Vanilla, OptiFine = source.OptiFine, OptiFineAsMod = source.OptiFineAsMod,
            ReleaseTime = source.ReleaseTime, IsSnapshot = source.IsSnapshot, IsFool = source.IsFool
        };
        foreach (var (loader, name) in source.ModLoaderVersions) copy.ModLoaderVersions.Add(loader, name);
        return copy;
    }
}
