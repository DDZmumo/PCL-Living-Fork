// SPDX-License-Identifier: MPL-2.0
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace PCLLF.Desktop.Backend;

public sealed partial record CustomHomeDocument
{
    // Names are translated before normalization. No type resolution, XAML
    // loader, property paths, scripted bindings or custom class activation.
    private static readonly IReadOnlyDictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["LauncherMarkupCard"] = "MyCard", ["LauncherMarkupImage"] = "MyImage",
        ["LauncherMarkupNotice"] = "MyHint", ["LauncherMarkupListItem"] = "MyListItem",
        ["LauncherMarkupLoading"] = "MyLoading", ["LauncherMarkupButton"] = "MyButton",
        ["LauncherMarkupTextButton"] = "MyTextButton", ["LauncherMarkupIconTextButton"] = "MyIconTextButton",
        ["LauncherMarkupTextBox"] = "TextBox", ["MyTextBox"] = "TextBox", ["MyCheckBox"] = "CheckBox",
        ["MyRadioBox"] = "RadioButton", ["MyRadioButton"] = "RadioButton", ["MyComboBox"] = "ComboBox",
        ["MyComboBoxItem"] = "ComboBoxItem", ["MySlider"] = "Slider", ["MyMenuItem"] = "Button",
        ["MyScrollViewer"] = "ScrollViewer", ["MyScrollBar"] = "ScrollBar"
    };

    private static string? KindOf(XName name)
    {
        var key = name.LocalName;
        if (name.NamespaceName == Local) return Widgets.Contains(key) ? key : Aliases.GetValueOrDefault(key);
        if (name.NamespaceName != Wpf) return null;
        return key == "Image" ? "MyImage" : Visuals.Contains(key) ? key : null;
    }

    private static string AttributeOf(string kind, string name) => (kind, name) switch
    {
        ("MyCard", "IsSwaped") => "IsSwapped",
        ("CheckBox" or "RadioButton", "Checked") => "IsChecked",
        ("Slider", "MinValue") => "Minimum",
        ("Slider", "MaxValue") => "Maximum",
        ("Button", "Header") => "Content",
        _ => name
    };

    // Only the block icons shared with the old offline help are valid image
    // resources. Do not turn arbitrary asset names into avares URIs.
    private static readonly Dictionary<string, string> Blocks = new[]
    {
        "Anvil", "CobbleStone", "CommandBlock", "Egg", "Fabric", "GoldBlock", "Grass", "GrassPath",
        "NeoForge", "OptiFabric", "RedstoneBlock", "RedstoneLampOff", "RedstoneLampOn"
    }.ToDictionary(name => name + ".png", name => name + ".png", StringComparer.OrdinalIgnoreCase);

    private static readonly Regex Variable = new(@"\{varia?ble:[\w-]{1,64}(?::(?<fallback>[^{}]{0,128}))?\}",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static string InlineText(XElement block)
    {
        var result = new System.Text.StringBuilder();
        Append(block);
        return result.ToString().Trim();

        void Append(XElement element)
        {
            foreach (var node in element.Nodes())
            {
                if (node is XText text) { result.Append(text.Value); continue; }
                if (node is not XElement child) continue;
                var line = ((IXmlLineInfo)child).LineNumber;
                if (child.Name.NamespaceName != Wpf || child.Name.LocalName is not
                    ("TextBlock.Inlines" or "Run" or "Span" or "Bold" or "Italic" or "Underline" or "LineBreak") ||
                    child.Attributes().Any(a => a.Name != "Text" || child.Name.LocalName != "Run") ||
                    (child.Name.LocalName == "LineBreak" || child.Attribute("Text") != null) &&
                    (child.HasElements || !string.IsNullOrWhiteSpace(child.Value)))
                    throw new InvalidDataException($"主页第 {line} 行不支持此内嵌文本或属性。");
                if (child.Name.LocalName == "LineBreak") result.Append('\n');
                else
                {
                    if (child.Attribute("Text") is { } run)
                    {
                        if (run.Value.TrimStart().StartsWith('{') && !run.Value.StartsWith("{}", StringComparison.Ordinal))
                            throw new InvalidDataException($"主页第 {line} 行不支持此标记扩展。");
                        result.Append(run.Value.StartsWith("{}", StringComparison.Ordinal) ? run.Value[2..] : run.Value);
                    }
                    Append(child);
                }
            }
        }
    }
}
