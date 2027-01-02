// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

internal sealed partial class LaunchPages : WorkspacePage
{
    internal async Task ExportLaunchScriptAsync(Instance game)
    {
        var page = Token;
        Pages.Worlds.CheckSelection(game, page);
        if (vm.LaunchScripts is not { } scripts) throw new IOException("当前宿主无法导出启动脚本。");
        string player = vm.Player;
        var local = Data.For(game);
        void CheckOffline()
        {
            Pages.Worlds.CheckSelection(game, page);
            if (vm.EffectiveMethod != LoginMethod.Offline || vm.Account != null || vm.External != null ||
                !local.AllowsLogin(null, null) || player != vm.Player)
                throw new IOException("请先选择离线角色。启动脚本不会保存正版或外置登录的凭据。");
        }
        CheckOffline();
        var mode = LaunchAccess.Proceed;
        if (vm.NeedsDemoChoice)
        {
            if (!await vm.ConfirmDemo()) return;
            CheckOffline();
            mode = LaunchAccess.Demo;
        }
        var label = mode == LaunchAccess.Demo ? "单人试玩" : "离线登录";
        if (!await vm.Confirm("导出启动脚本", $"将为「{game.Id}」生成仅供本人在本机使用的 .{scripts.Extension} 脚本，使用{label}角色「{player}」。\n\n" +
            "请先退出启动器，运行脚本时会通过本机启动器在后台校验并启动游戏。脚本不保存登录凭据，不会自动下载缺失文件。更换实例、账号、配置或更新启动器后请重新导出。")) return;
        CheckOffline();
        var path = await Pages.Export.SaveExportAs("启动 " + game.Id, scripts.Extension, "选择脚本保存位置");
        if (path == null) return;
        CheckOffline();
        string java = local.ResolveJava(game, vm.JavaPath, vm.Runtimes);
        if (!vm.TrySave()) return;
        await vm.Job("导出启动脚本", (progress, ct) =>
        {
            progress.Report(new(0, 0, "正在核对本地实例、Java 和离线角色…"));
            return scripts.ExportAsync(game, player, java, mode, path, ct);
        }, retryable: false, access: JobAccess.Snapshot(game));
    }
}
