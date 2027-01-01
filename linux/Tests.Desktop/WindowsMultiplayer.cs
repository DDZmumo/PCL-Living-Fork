// SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    // No helper, account, diagnostic probe or game is launched. Even loopback HTTP is handled in memory.
    private static async Task CheckWindowsMultiplayer(Window window, Workbench vm)
    {
        if (!DesktopTerracotta.Windows) return;
        var host = window.GetVisualDescendants().OfType<WorkspaceHost>().Single();
        var session = vm.Multiplayer;
        var saved = vm.Page;
        var motion = vm.Data.Motion;
        var confirm = vm.Confirm;
        using var helper = new RoomFixture();
        IEnumerable<T> Visible<T>() where T : Control => host.GetVisualDescendants().OfType<T>()
            .Where(control => control.IsEffectivelyVisible);
        Button? Find(string text) => Visible<Button>().SingleOrDefault(b => Equals(b.Content, LauncherText.Get(text)));
        bool Shows(string text) => Visible<TextBlock>().Any(t => t.Text == LauncherText.Get(text));
        async Task Go(Route page)
        {
            vm.Go(page);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Check(vm.Page == page, "Windows multiplayer route " + page);
        }
        async Task Click(string text)
        {
            await Until(() => Find(text) is { IsEffectivelyEnabled: true }, "Windows multiplayer button " + text);
            Find(text)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        }
        try
        {
            vm.Data.Motion = false;
            await Go(Route.Component);
            await Until(() => Find("下载组件") is { IsEffectivelyEnabled: true }, "automatic local component check");
            Check(Shows("v" + DesktopTerracotta.Version) && Shows("启动器适配版本") && Find("检查更新") != null &&
                !Visible<TextBlock>().Any(t => t.Text?.Contains("Linux x86_64") == true), "Windows release and upstream cards");
            await Click("校验文件");
            await Until(() => Find("校验文件") is { IsEffectivelyEnabled: true }, "manual verification completed");
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Check(Visible<GlassPanel>().All(p => p.Bounds.Height > 21), "no empty notification plate above the component");
            Snapshot(window, "windows-terracotta-component");
            await Click("返回联机大厅");
            Check(Find("下载并启用") != null && Find("开始检测") != null, "explicit component download and diagnostics");
            Check(await session.EnableAsync(helper.Start) == TerracottaResult.Succeeded, "enable local fixture");
            await Click("创建房间");
            await Until(() => Shows("U/fixture") && Find("复制") != null, "host code");
            Snapshot(window, "windows-terracotta-host");
            await Go(Route.Component);
            await Until(() => Find("下载组件") is { IsEffectivelyEnabled: false }, "protect in-use component");
            Check(Shows("请先退出房间"), "active room warns before replacement");
            await Go(Route.Join);
            await Click("离开房间");
            await Until(() => Find("加入房间") != null, "join lobby");
            Check(!Find("加入房间")!.IsEffectivelyEnabled, "empty code disabled");
            Visible<TextBox>().Single(b => b.MaxLength == 512).Text = " U/fixture&guest=1 ";
            await Click("加入房间");
            await Until(() => Shows("127.0.0.1:25565") && Find("检测游戏端口") != null, "guest endpoint and diagnostics");
            Check(helper.Calls.Any(q => q.StartsWith("/state/guesting?room=U%2Ffixture%26guest%3D1")), "escape room query");
            Snapshot(window, "windows-terracotta-guest");
            vm.Confirm = (_, _) => Task.FromResult(false);
            await Click("停止服务");
            Check(session.ReadSnapshot().HasActiveRoom, "cancel stop keeps room");
            vm.Confirm = (_, _) => Task.FromResult(true);
            await Click("停止服务");
            await Until(() => session.ReadSnapshot() is { IsIdle: true, Room: null } && Find("下载并启用") != null, "stop room");
            Check(helper.Calls.Count(q => q == "/panic?peaceful=true") == 1, "single peaceful stop");
            Console.WriteLine("PASS Windows Terracotta local install status, host, join, diagnostics controls, admission and stop");
        }
        finally
        {
            if (session.ReadSnapshot().Room != null) await session.DisableAsync();
            vm.Confirm = confirm;
            vm.Data.Motion = motion;
            vm.Go(saved);
        }
    }

    private sealed class RoomFixture : HttpMessageHandler
    {
        public readonly ConcurrentQueue<string> Calls = new();
        private volatile TerracottaRoom room = new("waiting", 1, null, null, null, null);
        public Task<TerracottaConnection> Start(CancellationToken token) => Task.FromResult(
            new TerracottaConnection(new HttpClient(this, false) { BaseAddress = new("http://127.0.0.1:12345/") }));
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.PathAndQuery;
            Calls.Enqueue(path);
            if (path.StartsWith("/state/scanning")) room = new("host-ok", 2, "U/fixture", null, null, null);
            if (path == "/state/ide") room = new("waiting", 3, null, null, null, null);
            if (path.StartsWith("/state/guesting?")) room = new("guest-ok", 4, null, "127.0.0.1:25565", null, null);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(room) });
        }
    }
}
