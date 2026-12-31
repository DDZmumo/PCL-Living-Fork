// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PCLCS;
using PCLLF.Desktop.Backend;
using SkiaSharp;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private static readonly Dictionary<string, Bitmap> assets = new();
    private static Bitmap Asset(string name)
    {
        if (assets.TryGetValue(name, out var image)) return image;
        using var input = AssetLoader.Open(new Uri($"avares://PCLLF.Avalonia.Modern/Assets/{name}.png"));
        return assets[name] = new Bitmap(input);
    }

    // Only retain downscaled pixels. Source images and the full-resolution decoder never live on the UI thread.
    private readonly Dictionary<string, byte[]> thumbnails = new();
    private readonly SemaphoreSlim iconSlots = new(4);
    private static byte[] DecodeThumbnail(byte[] payload)
    {
        using var data = SKData.CreateCopy(payload);
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("无法读取项目图标。");
        var size = codec.Info;
        if (size.Width is < 1 or > 2048 || size.Height is < 1 or > 2048 ||
            codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp or SKEncodedImageFormat.Gif))
            throw new InvalidDataException("图标尺寸或格式不正确。");
        using var bitmap = SKBitmap.Decode(codec) ?? throw new InvalidDataException("项目图标数据不完整。");
        double scale = Math.Min(1, 96d / Math.Max(size.Width, size.Height));
        var target = new SKImageInfo(Math.Max(1, (int)(size.Width * scale)), Math.Max(1, (int)(size.Height * scale)));
        using var small = bitmap.Resize(target, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        using var encoded = small.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private Control Thumbnail(Favorite project, int size, CancellationToken token)
    {
        var image = new Image { Source = Asset("NoIcon"), Width = size, Height = size, Stretch = Stretch.Uniform,
            Clip = new RectangleGeometry(new Rect(0, 0, size, size), size * .22, size * .22) };
        if (string.IsNullOrWhiteSpace(project.IconUrl)) return image;
        ViewportImage.Load(image, token, async ct =>
        {
            var url = project.IconUrl;
            if (thumbnails.TryGetValue(url, out var cached)) return cached;
            await iconSlots.WaitAsync(ct);
            try
            {
                if (thumbnails.TryGetValue(url, out cached)) return cached;
                var raw = await Downloads.ReadIcon(url, ct);
                var bytes = await Task.Run(() => DecodeThumbnail(raw), ct);
                ct.ThrowIfCancellationRequested();
                if (thumbnails.Count >= 128) thumbnails.Remove(thumbnails.Keys.First());
                thumbnails[url] = bytes;
                return bytes;
            }
            finally { iconSlots.Release(); }
        });
        return image;
    }

    private static TextBlock SingleLine(string text, double size = 14, bool bold = false)
    {
        var label = Text(text, size, bold);
        label.TextWrapping = TextWrapping.NoWrap;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.MaxLines = 1;
        return label;
    }

    private static Grid Leading(Control mark, Control content, double spacing = 12)
    {
        var grid = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = spacing };
        Grid.SetColumn(content, 1);
        grid.Children.Add(mark);
        grid.Children.Add(content);
        return grid;
    }

    private static Border Chip(string label, double fontSize = 11, bool accent = false)
    {
        var chip = Surface(SingleLine(label, fontSize), accent ? "Picked" : "Field", 4, false);
        chip.Padding = new Thickness(5, 1);
        chip.VerticalAlignment = VerticalAlignment.Center;
        return chip;
    }

    private static string DownloadCount(long count) => count switch
    {
        > 100000000 => $"{count / 100000000d:0.##} 亿",
        > 100000 => $"{count / 10000} 万",
        _ => count.ToString()
    };

    private static string UpdatedAgo(DateTimeOffset? timestamp)
    {
        if (timestamp == null) return "下载";
        var age = DateTimeOffset.Now - timestamp.Value;
        return "下载 · " + (age.TotalDays >= 365 ? $"{age.Days / 365} 年前" :
            age.TotalDays >= 30 ? $"{age.Days / 30} 个月前" : age.TotalDays >= 1 ? $"{age.Days} 天前" :
            age.TotalHours >= 1 ? $"{(int)age.TotalHours} 小时前" : "刚刚");
    }

    // Let a long project title keep priority over tags. Never let a tag push the heart out of the row.
    private static Control ProjectTitle(Favorite item)
    {
        var title = SingleLine(item.Title, 15, true);
        if (item.Tags is not { Length: > 0 }) return title;
        var tags = Row();
        tags.Spacing = 5;
        foreach (var tag in item.Tags.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().Take(6))
            tags.Children.Add(Chip(tag, 10));
        var row = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 7 };
        row.Children.Add(title);
        Grid.SetColumn(tags, 1);
        row.Children.Add(tags);
        row.SizeChanged += (_, e) =>
        {
            var width = Math.Max(0, e.NewSize.Width);
            title.MaxWidth = width;
            title.Measure(new Size(width, double.PositiveInfinity));
            width -= title.DesiredSize.Width + row.ColumnSpacing;
            foreach (var tag in tags.Children)
            {
                tag.IsVisible = true;
                tag.Measure(Size.Infinity);
                width -= tag.DesiredSize.Width;
                tag.IsVisible = width >= 0;
                width -= tags.Spacing;
            }
        };
        return row;
    }

    private (Route Page, Vector Offset)? projectPosition;
    private Grid ProjectRow(Favorite item, CancellationToken ct, bool showVersion, bool showLoader, bool saved = false,
        bool header = false, bool unverified = false)
    {
        var context = string.Join(" ", new[] { showLoader ? item.Loaders : null, showVersion ? item.GameVersions : null }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        var metadata = SingleLine((context.Length > 0 ? context + " · " : "") + "Modrinth" +
            (unverified ? " · " + LauncherText.Get("兼容性待确认") : ""), 12);
        metadata.Classes.Add("muted");
        var labels = Stack(ProjectTitle(item), metadata);
        labels.Spacing = 2;
        var details = Leading(Thumbnail(item, 32, ct), labels);
        if (!saved && !header && item.Downloads > 0)
        {
            var amount = SingleLine(DownloadCount(item.Downloads), 14, true);
            var age = SingleLine(UpdatedAgo(item.Updated), 11);
            age.Classes.Add("muted");
            age.TextAlignment = amount.TextAlignment = TextAlignment.Right;
            var stats = Stack(amount, age);
            stats.Spacing = 2;
            stats.MinWidth = 64;
            stats.Margin = new Thickness(6, 0, 8, 0);
            details = Pair(details, stats);
        }
        var open = Btn(item.Title, () =>
        {
            if (header) return;
            projectPosition = (vm.Page, viewer.Offset);
            vm.OpenDetail(item);
        });
        open.IsHitTestVisible = open.Focusable = !header;
        open.Classes.Clear();
        open.Classes.Add("row");
        open.Padding = new Thickness(8, 0);
        open.Height = 52;
        open.Content = details;
        Avalonia.Automation.AutomationProperties.SetName(open, item.Title);
        var hint = string.Join("\n", new[] { item.Title, string.Join(" · ", item.Tags ?? []),
            unverified ? "当前仅依据项目标签匹配，打开详情获取文件列表后可核实该版本与加载器组合。" : "", item.Description }
            .Where(t => !string.IsNullOrWhiteSpace(t)));
        ToolTip.SetTip(open, new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 });
        var row = Pair(open, FavoriteButton(item, ct, saved));
        row.ColumnSpacing = 0;
        var line = Divider();
        line.VerticalAlignment = VerticalAlignment.Bottom;
        line.Margin = new Thickness(52, 0, 0, 0);
        line.Opacity = .43;
        line.IsHitTestVisible = false;
        Grid.SetColumnSpan(line, 2);
        row.Children.Add(line);
        if (Data.Motion)
        {
            var pose = new Pose(row);
            row.Loaded += (_, _) => new Motion(row, 0, .32, .9, v => pose.Apply(v, 12 * (1 - v), .98 + .02 * v)).To(1);
        }
        return row;
    }

    private Button FavoriteButton(Favorite item, CancellationToken ct, bool redraw)
    {
        Favorite? Find() => Data.Favorites.Find(p => p.Id == item.Id);
        var button = new Button { Classes = { "icon" }, Width = 42, Height = 36, VerticalAlignment = VerticalAlignment.Center };
        void Update()
        {
            bool saved = Find() != null;
            var heart = Glyph(Filled(saved ? LegacyBaseIcons.IconButtonLikeFill : LegacyBaseIcons.IconButtonLikeLine));
            heart.Margin = default;
            heart.Width = heart.Height = 17;
            button.Content = heart;
            var action = Data.Collections.Count > 1 ? "管理收藏夹" : saved ? "取消收藏" : "收藏";
            ToolTip.SetTip(button, action);
            Avalonia.Automation.AutomationProperties.SetName(button, action + " " + item.Title);
        }
        void Save(string? folder, bool add)
        {
            ct.ThrowIfCancellationRequested();
            if (add)
            {
                Data.ImportFavorites([item with { Note = Data.NoteFor(item.Id) }], folder ?? Data.Collections[0]);
                SetFavoriteType(Kinds.First(k => k.Value == item.Type).Key);
            }
            else if (folder != null) Data.ChangeMembership(folder, new HashSet<string> { item.Id }, false);
            else
            {
                Data.RemoveFavorites(new HashSet<string> { item.Id });
                selectedFavorites.Remove(item.Id);
            }
            vm.Save();
            Update();
            if (redraw) vm.Redraw();
        }
        Update();
        button.Click += (_, _) =>
        {
            if (ct.IsCancellationRequested) return;
            var saved = Find();
            if (Data.Collections.Count == 1)
            {
                _ = Guard(() => { Save(null, saved == null); return Task.CompletedTask; });
                return;
            }
            var rows = Stack();
            rows.Spacing = 3;
            var scroll = Scroll(rows);
            scroll.MaxHeight = 290;
            scroll.MaxWidth = 330;
            var flyout = new Flyout { Content = scroll, FlyoutPresenterClasses = { "priority" } };
            void Option(string label, string? group, bool add)
            {
                var choice = AsyncBtn(label, async () =>
                {
                    flyout.Hide();
                    if (add && group == null && (group = await EditFavoriteFolder(ct)) == null) return;
                    Save(group, add);
                });
                choice.Content = SingleLine(label, 13);
                choice.HorizontalAlignment = HorizontalAlignment.Stretch;
                ToolTip.SetTip(choice, label);
                rows.Children.Add(choice);
            }
            if (saved == null) Option(Data.Collections[0], Data.Collections[0], true);
            foreach (var group in Data.Collections.Skip(1))
            {
                var member = saved != null && Data.InFavoriteFolder(saved, group);
                Option(LauncherText.Format(member ? "移出「{0}」" : "加入「{0}」", group), group, !member);
            }
            Option("新建收藏夹", null, true);
            if (saved != null) Option("从所有收藏夹取消收藏", null, false);
            flyout.ShowAt(button);
        };
        return button;
    }
}
