// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using PCLCS;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private ContentControl? customHome;
    private CancellationTokenSource? homeLoad;

    internal void BindCustomHome(ContentControl outlet, Workbench model)
    {
        customHome = outlet;
        outlet.ClipToBounds = true;
        _ = LoadHomeAsync(model);
    }

    internal void RefreshCustomHome() => _ = LoadHomeAsync(vm);

    private async Task LoadHomeAsync(Workbench model)
    {
        homeLoad?.Cancel();
        if (customHome == null || model.Lifetime.IsCancellationRequested) return;
        var selected = model.Data.Home;
        if (selected.Source == HomeSource.Blank)
        {
            customHome.Content = null;
            return;
        }

        using var request = CancellationTokenSource.CreateLinkedTokenSource(model.Lifetime.Token);
        homeLoad = request;
        bool Current() => !request.IsCancellationRequested && homeLoad == request && model.Data.Home == selected;
        try
        {
            var page = await Task.Run(() => CustomHomeDocument.Load(selected, request.Token), request.Token);
            if (Current() && page != null) customHome.Content = HomeView(page, false);
        }
        catch (Exception error)
        {
            if (Current()) customHome.Content = Card(Caption("加载主页失败", error.Message),
                Row(Btn("重试", RefreshCustomHome), Nav("个性化", Route.Appearance)));
        }
        finally { if (homeLoad == request) homeLoad = null; }
    }

    private Control CustomHomeSettings()
    {
        var token = Token;
        HomeSource[] sources = [HomeSource.Blank, HomeSource.Tips, HomeSource.Local];
        var draft = sources.Contains(Data.Home.Source) ? Data.Home : new HomeSettings();
        string[] choices = [LauncherText.Get("空白"), LauncherText.Get("预设") + " · " + LauncherText.Get("你知道吗？"),
            LauncherText.Get("本地文件")];
        var picker = Combo(choices, choices[Array.IndexOf(sources, draft.Source)]);
        AutomationProperties.SetName(picker, "主页内容");
        var file = Hint("");
        var preview = new Border { MaxHeight = 270, ClipToBounds = true };
        var status = Hint("");
        int revision = 0;
        CustomHomeDocument? loaded = null;
        var apply = Btn("应用主页", () =>
        {
            // Publish exactly what was previewed. A later F5 or restart reads the selected file again.
            var content = loaded == null ? null : HomeView(loaded, false);
            var previous = Data.Home;
            Data.Home = draft;
            try { Data.Save(); }
            catch { Data.Home = previous; throw; }
            homeLoad?.Cancel();
            if (customHome != null) customHome.Content = content;
            status.Text = "已应用，返回主页即可查看。";
        }, true);
        var local = Lines(6, file, Hint("仅使用所选文件和内置图片。不会加载远程内容、启动游戏或运行程序。"));
        var choose = AsyncBtn("选择文件", async () =>
        {
            if (await Pick("本地主页文件", "*.xaml") is not { } path) return;
            draft = new(HomeSource.Local, path);
            await Preview();
        });
        var reload = AsyncBtn("刷新预览", Preview);
        var copyExample = AsyncBtn("复制示例", () => Copy("""
            <local:MyCard Title="我的主页" Margin="0,0,0,15" CanSwap="True">
              <StackPanel Margin="25,40,23,15">
                <TextBlock Text="今天是 {date}" TextWrapping="Wrap" FontSize="16"/>
                <local:MyHint Text="{hint}" Theme="Blue" Margin="0,12,0,12"/>
                <local:MyButton Text="刷新主页" EventType="刷新主页"/>
              </StackPanel>
            </local:MyCard>
            """));
        ToolTip.SetTip(copyExample, "将示例复制到剪贴板，保存为 Custom.xaml 后即可选择此文件。");
        var actions = new WrapPanel { Children = { choose, copyExample, reload, apply } };
        foreach (var button in actions.Children) button.Margin = new Thickness(0, 0, 8, 6);

        void ChangeSource()
        {
            if (picker.SelectedIndex < 0) return;
            draft = draft with { Source = sources[picker.SelectedIndex] };
            local.IsVisible = choose.IsVisible = copyExample.IsVisible = draft.Source == HomeSource.Local;
            reload.IsVisible = draft.Source != HomeSource.Blank;
            _ = Preview();
        }

        async Task Preview()
        {
            int turn = ++revision;
            var selection = draft;
            apply.IsEnabled = false;
            loaded = null;
            preview.Child = null;
            file.Text = selection.File ?? "请选择 Custom.xaml 或其他本地主页文件。";
            if (selection.Source == HomeSource.Local && selection.File == null)
            {
                status.Text = "选择文件后将显示预览。";
                return;
            }
            status.Text = "正在加载预览…";
            try
            {
                var page = selection.Source == HomeSource.Blank ? null :
                    await Task.Run(() => CustomHomeDocument.Load(selection, token), token);
                if (turn != revision || token.IsCancellationRequested) return;
                if (page != null) preview.Child = HomeView(page, true);
                status.Text = selection == Data.Home ? "当前主页" : "应用后生效";
                if (page != null) status.Text += " · 预览中已停用按钮操作";
                loaded = page;
                apply.IsEnabled = true;
            }
            catch (Exception error)
            {
                if (turn == revision && !token.IsCancellationRequested) status.Text = "无法加载预览。" + error.Message;
            }
        }
        picker.SelectionChanged += (_, _) => ChangeSource();
        ChangeSource();
        var details = Lines(8, local, actions, status, preview);
        details.Margin = new Thickness(0, 10);
        return SectionBox("主页", Setting("主页内容", "启动页右侧显示的内容。", picker), details,
            Setting("显示最近游玩的存档", "在主页列出最近进入的存档，需要支持 Quick Play 的 1.20 及以上版本。",
                Toggle("显示最近游玩的存档", Data.RecentWorlds, enabled =>
                {
                    Data.RecentWorlds = enabled;
                    vm.UpdateRecent();
                })));
    }

    private Control HomeView(CustomHomeDocument page, bool preview)
    {
        var stack = Lines(10);
        stack.VerticalAlignment = VerticalAlignment.Top;
        stack.Margin = preview ? new Thickness(2, 3, 12, 12) : new Thickness(25, 25, 25, 10);
        if (page.Notices.Count > 0) stack.Children.Add(Card(Hint(string.Join(" ", page.Notices))));
        foreach (var item in page.Items) stack.Children.Add(HomeElement(item, preview));
        var view = Scroll(stack);
        FadeScrollEdges(view);
        if (!preview) SmoothScroll(view, vm.Lifetime.Token);
        return view;
    }

    private async Task RunHomeAction(HomeItem item)
    {
        if (!vm.IsHome || vm.Living) return;
        var token = Token;
        string data = item.Get("EventData");
        switch (item.Get("EventType"))
        {
            case "刷新页面" or "刷新主页": RefreshCustomHome(); break;
            case "打开网页":
                if (await vm.Confirm("允许自定义主页打开此网页吗？", data) && !token.IsCancellationRequested)
                    OpenInformationSite(data);
                break;
            case "复制文本":
                if (await vm.Confirm("允许自定义主页复制以下文本吗？", data) && !token.IsCancellationRequested)
                    await Copy(data);
                break;
            case "弹出窗口" when TopLevel.GetTopLevel(this) is Window window:
                await ConfirmAsync(window, "自定义主页", data.Replace('|', '\n').Replace("\\n", "\n"), false);
                break;
            case "打开帮助":
                var catalog = helpCatalog ?? await Task.Run(() => InformationCatalog.Load(token), token);
                if (token.IsCancellationRequested) return;
                if (catalog.Resolve(data) is not { Markup: not null } topic)
                    throw new InvalidDataException("没有找到对应的本地帮助。");
                helpCatalog = catalog;
                helpTrail.Push((topic.Id, topic.Title, default));
                Go(Route.Help);
                break;
        }
    }
}
