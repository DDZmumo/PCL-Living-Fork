// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using PCLLF.Agent.Core.Bridges;
using PCLLF.WorldPreview.Core;

namespace PCL;

internal sealed class LauncherWorldBridge : IWorldPreviewBridge
{
    static readonly string[] Ids = ["","desert_pyramid","jungle_pyramid","swamp_hut","igloo","village",
        "ocean_ruin","shipwreck","monument","mansion","pillager_outpost","ruined_portal","ruined_portal_nether",
        "ancient_city","buried_treasure","mineshaft","desert_well","geode","fortress","bastion_remnant","end_city",
        "end_gateway","end_island","trail_ruins","trial_chambers","stronghold"];

    public async Task<StructurePrediction?> FindAsync(WorldPreviewTarget query, string structure, CancellationToken token)
    {
        if (!LauncherAgentConfigStore.Current.Enabled) return null;
        string id = BiomeKey.Short(structure.Trim().ToLowerInvariant().Replace(' ', '_'));
        int type = Array.IndexOf(Ids, id);
        if (type < 0) type = Array.IndexOf(SeedWorldSource.Structures, id);
        if (type <= 0 || !SeedWorldSource.InDimension(type, (WorldDimension)query.Dimension)) return null;
        using var generator = new SeedWorldSource(SeedWorldSource.ParseSeed(query.Seed), SeedWorldSource.ResolveVersion(query.Version));
        var pin = await generator.FindStructureAsync((WorldDimension)query.Dimension, query.X, query.Z, type, token).ConfigureAwait(false);
        return pin.HasValue ? new(pin.Value.Label, pin.Value.X, pin.Value.Z, generator.VersionLabel) : null;
    }
    public async Task<bool> OpenAsync(WorldPreviewTarget query, CancellationToken token)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null) return false;
        return await dispatcher.InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            if (!LauncherAgentConfigStore.Current.Enabled) return false;
            var request = new WorldSeedRequest(SeedWorldSource.ParseSeed(query.Seed), query.Version, null, null, null,
                query.X, query.Z, query.Dimension);
            if (LauncherShellSession.UsesClassic) return LauncherEntryPoint.ExploreClassicWorld(request);
            if (ModMain.FrmMain is not { GlassShellActive: true } main) return false;
            main.PageChange(new FormMain.PageStackData { Page = FormMain.PageType.Other, Additional = request },
                FormMain.PageSubType.OtherWorldExplorer);
            return main.PageCurrent.Page == FormMain.PageType.Other && main.PageCurrentSub == FormMain.PageSubType.OtherWorldExplorer;
        }, System.Windows.Threading.DispatcherPriority.Normal, token);
    }
}
