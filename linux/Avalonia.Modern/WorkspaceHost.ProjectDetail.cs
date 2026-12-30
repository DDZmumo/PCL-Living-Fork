// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PCLCS;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private void ProjectSummary(Favorite project, CancellationToken ct)
    {
        var content = Stack();
        var note = Card(content);
        var edit = new Button { Classes = { "slim" } };
        edit.Click += (_, _) => RenderNote(true);
        var actions = new WrapPanel();
        void Command(Button button)
        {
            button.Margin = new Thickness(0, 0, 10, 5);
            actions.Children.Add(button);
        }
        Command(project.Type == "map" ? Nav("浏览地图", Route.Map) : Btn("转到 Modrinth",
            () => Visit("https://modrinth.com/" + project.Type + "/" + Uri.EscapeDataString(project.Id))));
        Command(AsyncBtn("复制名称", () => Copy(project.Title)));
        Command(edit);
        var header = ProjectRow(project, ct, true, true, header: true);
        Add(Card(header, actions, Hint(project.Description)), note);

        void SaveNote(string? text)
        {
            Data.SetProjectNote(project.Id, text);
            vm.Save();
            RenderNote(false);
        }
        void RenderNote(bool editing)
        {
            string text = Data.NoteFor(project.Id);
            edit.Content = LauncherText.Get(text == "" ? "添加备注" : "编辑备注");
            content.Children.Clear();
            note.IsVisible = editing || text.Length > 0;
            if (!note.IsVisible) return;
            var title = Text("备注", 14, true);
            if (!editing)
            {
                var commands = Row(Btn("编辑", () => RenderNote(true)), Btn("删除", () => SaveNote(null)));
                content.Children.Add(Pair(title, commands));
                content.Children.Add(Text("“" + text + "”", 13));
                return;
            }
            var field = Edit("备注内容", text);
            field.MaxLength = ResourceNoteStore.MaxLength;
            field.AcceptsReturn = true;
            field.TextWrapping = TextWrapping.Wrap;
            field.VerticalContentAlignment = VerticalAlignment.Top;
            field.MinHeight = 84;
            field.MaxHeight = 240;
            field.Loaded += (_, _) => { field.Focus(); field.CaretIndex = text.Length; };
            content.Children.Add(title);
            content.Children.Add(field);
            content.Children.Add(Pair(Hint("备注只保存在本机，会显示在详情页和收藏列表里。"),
                Row(Btn("保存", () => SaveNote(field.Text), true), Btn("取消", () => RenderNote(false)))));
        }
        escapeAction = () =>
        {
            if (!content.Children.OfType<TextBox>().Any()) return false;
            RenderNote(false);
            return true;
        };
        RenderNote(false);
    }

    private Grid ProjectFile(CatalogFile file, string title, Func<Task> install, bool saveOnly = false)
    {
        var information = new List<string>();
        if (saveOnly) information.Add("另存为");
        if (file.Loaders.Length > 0) information.Add(string.Join("、", file.Loaders));
        var name = Path.GetFileNameWithoutExtension(file.Name);
        if (name != title) information.Add(name);
        if (file.Required.Length > 0) information.Add($"{file.Required.Length} 项前置");
        if (file.Downloads > 0) information.Add("下载 " + DownloadCount(file.Downloads));
        information.Add($"{file.Size / 1048576d:F2} MiB");
        var description = string.Join(" · ", information);
        var subtitle = SingleLine(description, 12);
        subtitle.Classes.Add("muted");
        var lines = Stack(SingleLine(title, 14, true), subtitle);
        lines.Spacing = 2;
        var icon = new Image { Source = Asset(file.Channel), Width = 32, Height = 32 };
        var open = AsyncBtn(title, install);
        open.Classes.Clear();
        open.Classes.Add("row");
        open.Height = 52;
        open.Padding = new Thickness(8, 0);
        open.Content = Leading(icon, lines);
        Avalonia.Automation.AutomationProperties.SetName(open, saveOnly ? "另存为 " + title : title);
        var date = file.Published?.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        ToolTip.SetTip(open, new TextBlock { MaxWidth = 430, TextWrapping = TextWrapping.Wrap,
            Text = title + "\n" + description + (date == null ? "" : "\n发布时间 " + date) });
        var save = Symbol(Filled(LegacyBaseIcons.IconButtonSave), "另存为", () => _ = Guard(() => SaveProjectFile(file)));
        save.Width = save.Height = 36;
        return WithHoverActions(open, Row(save));
    }

    private async Task SaveProjectFile(CatalogFile file)
    {
        RequireIdle();
        var ct = Token;
        var target = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "另存为", SuggestedFileName = file.Name,
            DefaultExtension = Path.GetExtension(file.Name).TrimStart('.')
        });
        if (target?.TryGetLocalPath() is not { } path || ct.IsCancellationRequested) return;
        await vm.Job("保存 " + file.Name, (_, token) =>
            Downloads.GetAsync(new Fetch(file.Url, path, file.Hash, file.Size), token));
    }
}
