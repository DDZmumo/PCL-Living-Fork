// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public partial class Workbench
{
    private bool preparingBundle;
    private bool NeedsBundle => Services.Bundle is { Prepared: false };

    internal async Task PrepareBundleAsync()
    {
        if (preparingBundle || Services.Bundle is not { Prepared: false } bundle) return;
        if (Running || Working || Scanning) { Notify("请先等待当前操作结束。"); return; }
        preparingBundle = true;
        try
        {
            var message = $"即将在独立游戏目录中安装「{bundle.Name}」{bundle.Version}，需要联网下载游戏及其依赖。请确认你信任整合包作者和其中的模组。\n\n" +
                (bundle.Enabled ? "已启用整合包模式。可在 设置 → 通用 查看和解除限制。\n\n" : "") +
                "取消后可从首页重新准备。不会自动导入原启动器配置。";
            if (!await Confirm("准备随包实例", message) || Lifetime.IsCancellationRequested || Running || Working || Scanning) return;
            if (Root != bundle.GameDirectory)
            {
                if (!runtime.ChangeRoot(bundle.GameDirectory)) { Notify("无法切回随包游戏目录，请等待当前操作结束。"); return; }
                CatalogChanged();
            }
            var workers = Data.Parallelism;
            Go(Route.Tasks);
            await Job("准备随包实例 " + bundle.Name, (progress, ct) => bundle.PrepareAsync(workers, progress, ct),
                retryable: false, access: bundle.PreparationAccess);
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested) { }
        catch (Exception e) { Report("随包准备失败 · " + e.Message); }
        finally { preparingBundle = false; }
        if (Lifetime.IsCancellationRequested || !bundle.Prepared) return;
        OnPropertyChanged(nameof(LaunchLabel));
        if (await RefreshCatalogAsync(bundle.Name) && Page == Route.Tasks) Home();
        if (!Lifetime.IsCancellationRequested) await DetectAsync();
    }

    internal async Task ReleaseBundle(bool permanently, CancellationToken token)
    {
        if (Services.Bundle is not { Restricted: true } bundle || bundle.PermanentlyUnlocked) return;
        if (Running || Working || preparingBundle) { Notify("请先结束游戏或等待当前任务完成。"); return; }
        if (!await Confirm(permanently ? "永久解除当前整合包限制" : "本次运行解除限制",
            "修改整合包内容可能导致更新或游戏启动失败。请先备份重要存档。\n" +
            (permanently ? "只记住此配置的选择，原始 ZIP 和其他启动器不会改变。" : "重启后将自动恢复作者设置。"))) return;
        token.ThrowIfCancellationRequested();
        if (Working || Running || preparingBundle) return;
        bundle.Unlock(permanently);
        RefreshVisibility();
        Notify(permanently ? "已解除当前配置的限制。" : "已临时解除限制，重启后恢复。");
    }

    internal static bool PackPageHidden(Route route) => route switch
    {
        Route.Install => PackGuard.Locked(PackFeature.Create),
        Route.Modpack => PackGuard.Locked(PackFeature.Import) || PackGuard.Locked(PackFeature.Create),
        Route.Mod => PackGuard.Locked(PackFeature.Mods),
        Route.Map or Route.Datapack => PackGuard.Locked(PackFeature.Maps),
        Route.ResourcePack => PackGuard.Locked(PackFeature.ResourcePacks),
        Route.Shader => PackGuard.Locked(PackFeature.Shaders),
        Route.Appearance => PackGuard.Locked(PackFeature.Personalization),
        Route.JavaDownload => PackGuard.Locked(PackFeature.Java),
        Route.GameModify => PackGuard.Locked(PackFeature.Minecraft) && PackGuard.Locked(PackFeature.Loader),
        Route.Export => PackGuard.Locked(PackFeature.Export),
        Route.Clone => PackGuard.Locked(PackFeature.Clone),
        Route.PackUpdate => PackGuard.Locked(PackFeature.OnlineUpdate) && PackGuard.Locked(PackFeature.LocalUpdate),
        Route.Updates => PackGuard.ModeEnabled(),
        _ => false
    };

    internal static bool PackRailHidden(int row) => row switch
    {
        1 => PackGuard.Locked(PackFeature.Download) || Group.All[0].Pages.All(item => PackPageHidden(item.Page)),
        2 => PackGuard.Locked(PackFeature.Favorites),
        3 => PackGuard.Locked(PackFeature.Link),
        5 => PackGuard.Locked(PackFeature.Other),
        _ => false
    };
}
