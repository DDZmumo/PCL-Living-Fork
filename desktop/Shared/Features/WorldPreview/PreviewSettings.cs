// SPDX-License-Identifier: MPL-2.0
#nullable enable
using PCLCS.Applications;

namespace PCL;

internal static class PreviewSettings
{
    // Read both values on the opening dispatcher. Loading, refresh and save → seed all use this snapshot.
    internal static PreviewConfiguration Capture()
    {
        bool forceCpu = Settings.Get<bool>("UiPreviewForceCpu");
        try
        {
            var selection = LauncherApplicationServices.Instances.ReadSnapshot();
            return new(selection.Folder ?? "", forceCpu, selection.Instance?.Name);
        }
        catch (Exception ex)
        {
            MeloongCore.Logger.Warn(ex, "读取地图预览的游戏目录失败");
            return new("", forceCpu);
        }
    }

    internal static PreviewSelection Select(ModMinecraft.McInstance instance, PCLCS.InstanceResourceEntryData entry) =>
        LauncherApplicationServices.Session.SelectPreview(Capture(), new(instance.Name, instance.PathVersion, instance.PathIndie), entry);
}
