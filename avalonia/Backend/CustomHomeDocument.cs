// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using PCLCS.Applications;

namespace PCLLF.Desktop.Backend;

public sealed record HomeItem(string Kind, IReadOnlyDictionary<string, string> Properties, IReadOnlyList<HomeItem> Children)
{
    public string Get(string key, string fallback = "") => Properties.GetValueOrDefault(key, fallback);
    public bool Flag(string key, bool fallback = false) => bool.TryParse(Get(key), out var v) ? v : fallback;
    public double Number(string key, double fallback, double max = 4096) =>
        double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? Math.Clamp(value, 0, max) : fallback;
}

// Offline subset of LauncherMarkupPolicy. XML is translated to inert data, never CLR types,
// property setters, resource lookups, variable storage or executable event descriptions.
public sealed record CustomHomeDocument(IReadOnlyList<HomeItem> Items, IReadOnlyList<string> Notices)
{
    private const string Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private const string Local = "clr-namespace:PCL;assembly=Plain Craft Launcher 2";
    private const string Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string Header = $"<StackPanel xmlns='{Wpf}' xmlns:wpf='{Wpf}' xmlns:local='{Local}' xmlns:x='{Xaml}'>";
    private static readonly HashSet<string> Containers = ["StackPanel", "Grid", "WrapPanel", "Border",
        "Grid.ColumnDefinitions", "Grid.RowDefinitions", "MyCard"];
    private static readonly HashSet<string> Visuals = ["StackPanel", "WrapPanel", "Grid", "Grid.ColumnDefinitions",
        "Grid.RowDefinitions", "ColumnDefinition", "RowDefinition", "Border", "TextBlock", "Label", "Button", "Separator", "Path"];
    private static readonly HashSet<string> Widgets = ["MyCard", "MyHint", "MyButton", "MyTextButton",
        "MyIconButton", "MyIconTextButton", "MyExtraTextButton", "MyListItem", "MyImage"];
    private static readonly HashSet<string> Members = ["Title", "Info", "Text", "Content", "ToolTip", "CanSwap",
        "IsSwapped", "Theme", "Type", "IsWarn", "ColorType", "Orientation", "TextAlignment", "TextWrapping",
        "FontSize", "FontWeight", "Foreground", "Background", "BorderBrush", "BorderThickness", "CornerRadius",
        "HorizontalAlignment", "VerticalAlignment", "Width", "Height", "MinHeight", "MinWidth", "MaxWidth",
        "MaxHeight", "Margin", "Padding", "Opacity", "IsEnabled", "IsHitTestVisible", "Visibility",
        "Grid.Column", "Grid.Row", "Grid.ColumnSpan", "Grid.RowSpan", "EventType", "EventData", "Logo", "LogoScale"];
    private static readonly string[] Hints =
    [
        "在版本选择页按 F11，可以切换隐藏实例的显示状态。",
        "使用 Alt + ← 可以返回上一页。",
        "在主页按 F5 可以重新读取已选择的本地主页文件。"
    ];
    // Same three destinations as the WPF offline preset. No requests are made while rendering it.
    private const string Tips = """
        <local:MyCard Title="你知道吗？">
          <TextBlock Text="{hint}" FontSize="13.5" />
          <WrapPanel Margin="0,8,0,0">
            <local:MyButton Text="获取官方 PCL" Margin="0,0,8,5" EventType="打开网页" EventData="https://meloong.com/PCL" />
            <local:MyButton Text="支持原作者" Margin="0,0,8,5" EventType="打开网页" EventData="https://afdian.com/a/LTCat" />
            <local:MyButton Text="购买正版 Minecraft" Margin="0,0,8,5" EventType="打开网页" EventData="https://www.minecraft.net/zh-hans/store/minecraft-java-bedrock-edition-pc" />
            <local:MyButton Text="刷新主页" EventType="刷新主页" />
          </WrapPanel>
        </local:MyCard>
        """;

    public static CustomHomeDocument? Load(HomeSettings selected, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (selected.Source == HomeSource.Blank) return null;
        if (selected.Source == HomeSource.Tips) return Parse(Tips, token);
        if (selected.Source != HomeSource.Local) throw new InvalidDataException("不支持此主页来源，请重新选择。");
        string? path = selected.File;
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.Replace('\\', '/').StartsWith("//", StringComparison.Ordinal) ||
            !path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) || path.AsSpan(2).Contains(':'))
            throw new InvalidDataException("请选择本地 .xaml 主页文件。");
        var file = new FileInfo(path);
        for (FileSystemInfo? entry = file; entry != null; entry = entry is FileInfo f ? f.Directory : ((DirectoryInfo)entry).Parent)
            if (entry.LinkTarget != null) throw new InvalidDataException("主页文件和上级目录不能是链接。");
        if (!file.Exists || file.Length == 0) throw new InvalidDataException("主页文件不存在或为空，请重新选择。");
        return Parse(LauncherContentDownload.ReadFile(file.FullName, LauncherContentDownload.MarkupBytes), token);
    }

    public static CustomHomeDocument Parse(string markup, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        LauncherContentDownload.ValidateMarkupSize(markup);
        string xml = Header + markup + "</StackPanel>";
        XmlReader Reader() => XmlReader.Create(new StringReader(xml), new XmlReaderSettings
        {
            XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit, IgnoreComments = true,
            MaxCharactersInDocument = LauncherContentDownload.MarkupBytes + 1024
        });
        // Enforce limits before materializing a tree, including any disabled event collections.
        int count = 0;
        using (var scan = Reader())
        {
            while (scan.Read())
            {
                token.ThrowIfCancellationRequested();
                if (scan.NodeType == XmlNodeType.ProcessingInstruction)
                    throw new InvalidDataException("主页不允许处理指令。");
                if (scan.NodeType == XmlNodeType.Element && (++count > 768 || scan.Depth > 24 || scan.AttributeCount > 36))
                    throw new InvalidDataException("主页控件过多或嵌套过深。");
            }
        }
        using var reader = Reader();
        var root = XElement.Load(reader, LoadOptions.SetLineInfo);
        var notices = new HashSet<string>();
        var now = DateTime.Now;
        string hint = Hints[Random.Shared.Next(Hints.Length)];
        var page = Read(root);
        if (page.Children.Count == 0) throw new InvalidDataException("主页中没有可显示的控件。");
        return new(page.Children, notices.ToArray());

        HomeItem Read(XElement element)
        {
            token.ThrowIfCancellationRequested();
            string kind = element.Name.LocalName;
            InvalidDataException Reject(string name) =>
                new($"主页第 {((IXmlLineInfo)element).LineNumber} 行不支持 {name[..Math.Min(name.Length, 80)]}。");
            if (!(element.Name.NamespaceName switch
            {
                Local => Widgets.Contains(kind),
                Wpf => Visuals.Contains(kind),
                _ => false
            })) throw Reject(kind);
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var attr in element.Attributes())
            {
                if (attr.IsNamespaceDeclaration)
                {
                    if (attr.Value is not (Wpf or Local or Xaml)) throw Reject("命名空间 " + attr.Value);
                    continue;
                }
                string key = attr.Name.LocalName;
                if (attr.Name.Namespace != XNamespace.None || !(Members.Contains(key) || key == "Source" && kind == "MyImage"
                    || kind == "Path" && key is "Data" or "Stretch" or "Fill"))
                    throw Reject(key);
                string value = attr.Value;
                if (value.Length > 16384) throw Reject("过长的属性 " + key);
                if (value.StartsWith("{}", StringComparison.Ordinal)) value = value[2..];
                else
                {
                    if (value.StartsWith("{variable:", StringComparison.Ordinal) &&
                        Regex.IsMatch(value, @"\A\{variable:[\w-]{1,64}:[^{}]{0,128}\}\z"))
                    {
                        notices.Add("变量仅显示默认值。");
                        value = value.Split(':', 3)[2][..^1];
                    }
                    if (key is "Text" or "Title" or "Info" or "Content" or "ToolTip")
                        value = value.Replace("{date}", now.ToString("yyyy-MM-dd")).Replace("{time}", now.ToString("HH:mm"))
                            .Replace("{hint}", hint);
                    if (value.TrimStart().StartsWith('{') && !((key is "Foreground" or "Background" or "BorderBrush" or "Fill") &&
                        Regex.IsMatch(value, @"\A\{(?:Dynamic|Static)Resource ColorBrush[1-8]\}\z"))) throw Reject("标记扩展 " + key);
                }
                fields.Add(key, value);
            }
            var children = new List<HomeItem>();
            foreach (var child in element.Elements())
            {
                if (child.Name == XName.Get("CustomEventService.Events", Local))
                {
                    notices.Add("已停用组合事件。");
                    continue;
                }
                if (!Containers.Contains(kind)) throw Reject(child.Name.LocalName);
                if ((child.Name.LocalName, kind) switch
                    {
                        ("RowDefinition", "Grid.RowDefinitions") or ("ColumnDefinition", "Grid.ColumnDefinitions") => false,
                        ("Grid.ColumnDefinitions" or "Grid.RowDefinitions", "Grid") => false,
                        ("RowDefinition" or "ColumnDefinition" or "Grid.ColumnDefinitions" or "Grid.RowDefinitions", _) => true,
                        (_, "Grid.ColumnDefinitions" or "Grid.RowDefinitions") => true,
                        _ => false
                    }) throw Reject(child.Name.LocalName);
                children.Add(Read(child));
            }
            string text = string.Concat(element.Nodes().OfType<XText>().Select(t => t.Value)).Trim();
            if (text.Length > 0 && (text.Length > 16384 || kind is not ("TextBlock" or "Label" or "Button") ||
                !fields.TryAdd("Text", text))) throw Reject("内嵌文本");
            string action = fields.GetValueOrDefault("EventType", "");
            string data = fields.GetValueOrDefault("EventData", "");
            bool enabled = action switch
            {
                "" or "刷新页面" or "刷新主页" => true,
                "打开网页" => data.Length <= 384 && LauncherLinks.TryOpen(data, _ => { }),
                "打开帮助" => LauncherContentDownload.LocalHelpName(data) != null,
                "复制文本" or "弹出窗口" => data.Length is > 0 and <= 384,
                _ => false
            };
            if (!enabled)
            {
                notices.Add("已停用不支持的操作或无效地址。");
                fields.Remove("EventType");
                fields.Remove("EventData");
            }
            if (kind == "Path" && !IsVector(fields.GetValueOrDefault("Data", ""))) throw Reject("无效的矢量图");
            foreach (var key in new[] { "Source", "Logo" })
            {
                if (!fields.TryGetValue(key, out var source)) continue;
                if (key == "Logo" && IsVector(source)) continue;
                const string prefix = "pack://application:,,,/images/Blocks/";
                if (source.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    Regex.IsMatch(source[prefix.Length..], @"\A[A-Za-z0-9]{1,48}\.png\z"))
                {
                    if (source.EndsWith("/Cobblestone.png", StringComparison.Ordinal)) fields[key] = prefix + "CobbleStone.png";
                    continue;
                }
                fields.Remove(key);
                notices.Add("仅显示内置方块图片，其他图片和图标已略过。");
            }
            return new(kind, fields, children);
        }
    }

    private static bool IsVector(string value) => value.Length is > 1 and <= 4096 &&
        Regex.IsMatch(value, @"\AM[0-9MmLlHhVvCcSsQqTtAaZz., +\r\n-]+\z") && !Regex.IsMatch(value, "[0-9]{7}");
}
